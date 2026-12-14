using Application.InventoryBalances.Reconciliation;
using Infrastructure.BackgroundWork;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Ledger.Reconciliation;

/// <summary>
/// Periodic read-only verification of inventory balances against the immutable
/// ledger (BAL-03 §6). Each cycle enumerates every warehouse once, in batches,
/// and runs the approved <see cref="IInventoryBalanceReconciler"/> per batch.
/// It repairs nothing and writes nothing to business data: the only outputs are
/// bounded structured logs (per-item warnings up to the configured cap, plus one
/// aggregate summary line) and low-cardinality metrics. Overlapping cycles
/// across instances are prevented by a non-blocking session advisory lock held
/// on a dedicated connection for the whole cycle; a cycle that cannot take the
/// lock skips immediately instead of queueing. Failures and cancellations abort
/// the current cycle (no totals are reported for it) and the loop simply runs
/// again on the next tick.
/// </summary>
internal sealed class InventoryBalanceVerificationWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<InventoryBalanceVerificationOptions> options,
    IHostEnvironment environment,
    ILogger<InventoryBalanceVerificationWorker> logger) : BackgroundService
{
    internal const string SucceededOutcome = "succeeded";
    internal const string SucceededWithFindingsOutcome = "succeeded_with_findings";
    internal const string SkippedLockOutcome = "skipped_lock_unavailable";
    internal const string CancelledOutcome = "cancelled";
    internal const string FailedOutcome = "failed";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        InventoryBalanceVerificationOptions settings = options.Value;

        if (!settings.Enabled)
        {
            logger.LogInformation("Inventory balance verification worker is disabled");
            return;
        }

        if (environment.IsEnvironment("Testing"))
        {
            logger.LogInformation("Inventory balance verification worker is disabled in the Testing environment");
            return;
        }

        try
        {
            await Task.Delay(settings.InitialDelay, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        using var timer = new PeriodicTimer(settings.Interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            long startedTimestamp = BackgroundWorkerMetrics.Start();
            InventoryBalanceVerificationCycleResult result = await RunCycleAsync(stoppingToken);
            BackgroundWorkerMetrics.Record(
                "inventory_balance_verification",
                result.Outcome,
                startedTimestamp,
                result.Totals?.MismatchCount ?? 0);
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Runs one bounded verification cycle and returns its low-cardinality outcome
    /// plus exact totals for completed cycles. Totals are null for skipped,
    /// cancelled and failed cycles so an incomplete cycle is never reported as a
    /// (possibly truncated) complete count. Never throws for operational failures.
    /// </summary>
    internal async Task<InventoryBalanceVerificationCycleResult> RunCycleAsync(CancellationToken cancellationToken = default)
    {
        InventoryBalanceVerificationOptions settings = options.Value;
        AsyncServiceScope lockScope = default;
        bool lockScopeCreated = false;
        ApplicationDbContext? lockContext = null;
        bool lockAcquired = false;

        try
        {
            // A dedicated context/connection holds the session advisory lock for
            // the whole cycle. Session locks survive across the per-batch
            // snapshot transactions of the reconciler (which use their own
            // pooled connections) and are released on unlock or disconnect.
            lockScope = scopeFactory.CreateAsyncScope();
            lockScopeCreated = true;
            lockContext = lockScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await lockContext.Database.OpenConnectionAsync(cancellationToken);
            lockAcquired = await lockContext.Database
                .SqlQueryRaw<bool>(
                    "SELECT pg_try_advisory_lock({0}) AS \"Value\"",
                    settings.AdvisoryLockKey)
                .SingleAsync(cancellationToken);

            if (!lockAcquired)
            {
                logger.LogDebug("Skipped inventory balance verification because another instance owns the lock");
                return new InventoryBalanceVerificationCycleResult(SkippedLockOutcome, null);
            }

            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            IInventoryBalanceReconciler reconciler =
                scope.ServiceProvider.GetRequiredService<IInventoryBalanceReconciler>();

            List<Guid> warehouseIds = await context.Warehouses.AsNoTracking()
                .OrderBy(warehouse => warehouse.Id)
                .Select(warehouse => warehouse.Id)
                .ToListAsync(cancellationToken);

            int totalKeys = 0;
            int matched = 0;
            int mismatches = 0;
            int negativeLedgerSums = 0;
            int orphanZeroRows = 0;
            int batchesCompleted = 0;
            int loggedFindings = 0;

            foreach (Guid[] batch in warehouseIds.Chunk(settings.WarehouseBatchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();

                int remainingLogBudget = settings.MaximumLoggedFindingsPerCycle - loggedFindings;
                int pageSize = Math.Clamp(
                    remainingLogBudget,
                    1,
                    InventoryBalanceReconciliationRequest.MaxPageSize);

                InventoryBalanceReconciliationResult result = await reconciler.ReconcileAsync(
                    new InventoryBalanceReconciliationRequest(batch, Page: 1, PageSize: pageSize),
                    cancellationToken);

                // Totals always come from the whole-batch summary, never from
                // the returned page, so capping logged items or paging can
                // neither truncate nor double-count them.
                totalKeys += result.Summary.TotalKeysCompared;
                matched += result.Summary.MatchedCount;
                mismatches += result.Summary.MismatchCount;
                negativeLedgerSums += result.Summary.NegativeLedgerSumCount;
                orphanZeroRows += result.Summary.OrphanZeroCount;
                batchesCompleted++;

                foreach (InventoryBalanceMismatch item in result.Items)
                {
                    if (loggedFindings >= settings.MaximumLoggedFindingsPerCycle)
                    {
                        break;
                    }

                    logger.LogWarning(
                        "Inventory balance mismatch: warehouse {WarehouseId}, material {MaterialId}, kind {Kind}, cached {CachedQuantity}, ledger {LedgerQuantity}, difference {Difference}",
                        item.WarehouseId,
                        item.MaterialId,
                        item.Kind,
                        item.CachedQuantity,
                        item.LedgerQuantity,
                        item.Difference);
                    loggedFindings++;
                }
            }

            var totals = new InventoryBalanceVerificationTotals(
                warehouseIds.Count,
                batchesCompleted,
                totalKeys,
                matched,
                mismatches,
                negativeLedgerSums,
                orphanZeroRows);

            logger.LogInformation(
                "Inventory balance verification completed: {WarehouseCount} warehouses in {BatchCount} batches, {TotalKeys} keys compared, {MatchedCount} matched, {MismatchCount} mismatches ({NegativeLedgerSumCount} negative ledger sums, {OrphanZeroCount} orphan-zero rows), {LoggedFindings} findings logged",
                totals.WarehouseCount,
                totals.BatchCount,
                totals.TotalKeysCompared,
                totals.MatchedCount,
                totals.MismatchCount,
                totals.NegativeLedgerSumCount,
                totals.OrphanZeroCount,
                loggedFindings);

            string outcome = totals.MismatchCount > 0 ? SucceededWithFindingsOutcome : SucceededOutcome;
            return new InventoryBalanceVerificationCycleResult(outcome, totals);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new InventoryBalanceVerificationCycleResult(CancelledOutcome, null);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Inventory balance verification cycle failed; it will be retried on the next cycle");
            return new InventoryBalanceVerificationCycleResult(FailedOutcome, null);
        }
        finally
        {
            if (lockContext is not null)
            {
                try
                {
                    if (lockAcquired)
                    {
                        await lockContext.Database.ExecuteSqlRawAsync(
                            "SELECT pg_advisory_unlock({0})",
                            new object[] { settings.AdvisoryLockKey },
                            CancellationToken.None);
                    }

                    await lockContext.Database.CloseConnectionAsync();
                }
                catch
                {
                    // Best effort only: closing the connection (scope disposal
                    // below) releases the session lock regardless.
                }
            }

            if (lockScopeCreated)
            {
                await lockScope.DisposeAsync();
            }
        }
    }
}

/// <summary>Outcome and (for completed cycles only) exact totals of one verification cycle.</summary>
internal sealed record InventoryBalanceVerificationCycleResult(
    string Outcome,
    InventoryBalanceVerificationTotals? Totals);

/// <summary>Aggregate counts of a completed cycle, summed from per-batch reconciler summaries.</summary>
internal sealed record InventoryBalanceVerificationTotals(
    int WarehouseCount,
    int BatchCount,
    int TotalKeysCompared,
    int MatchedCount,
    int MismatchCount,
    int NegativeLedgerSumCount,
    int OrphanZeroCount);
