using System.Text.Json;
using Application.Abstractions.Audit;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Ledger;
using Application.InventoryBalances.Reconciliation;
using Application.InventoryBalances.Repair;
using Domain.AuditLogs;
using Domain.Common;
using Domain.InventoryBalances;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Infrastructure.Ledger.Repair;

internal sealed class InventoryBalanceRepairer(
    ApplicationDbContext dbContext,
    IApplicationTransaction transaction,
    IInventoryKeyLock inventoryKeyLock,
    IScopeAuthorizationService authorization,
    IAuditOperationContextAccessor auditContext,
    IDateTimeProvider dateTimeProvider) : IInventoryBalanceRepairer
{
    private const string RepairPermission = "inventory.balance.repair";

    public async Task<Result<InventoryBalanceRepairResult>> RepairAsync(
        InventoryBalanceRepairRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? reason = request.NormalizeAndValidate(out string? validationFailure);
        if (validationFailure is not null)
        {
            return Result.Failure<InventoryBalanceRepairResult>(RepairErrors.InvalidRequest(validationFailure));
        }

        if (!await authorization.HasPermissionAsync(request.ActorId, RepairPermission, cancellationToken))
        {
            return Result.Failure<InventoryBalanceRepairResult>(InventoryBalanceErrors.Forbidden);
        }

        Guid warehouseId = request.Items[0].WarehouseId;
        if (!await authorization.HasPermissionInScopeAsync(
                request.ActorId, RepairPermission, ScopeType.Warehouse, warehouseId, cancellationToken))
        {
            // Do not disclose whether a selected key exists outside the actor's scope.
            return Result.Failure<InventoryBalanceRepairResult>(InventoryBalanceErrors.Forbidden);
        }

        AuditOperationDescriptor? descriptor = auditContext.Current;
        if (descriptor?.UserId != request.ActorId)
        {
            return Result.Failure<InventoryBalanceRepairResult>(RepairErrors.AuditActorMissing);
        }
        descriptor.AddActionOverride("InventoryBalance", AuditActions.Update);

        Result<InventoryBalanceRepairResult> result = await transaction.ExecuteAsync(
            ct => RepairInTransactionAsync(request, reason!, ct),
            cancellationToken);
        return result;
    }

    private async Task<Result<InventoryBalanceRepairResult>> RepairInTransactionAsync(
        InventoryBalanceRepairRequest request,
        string reason,
        CancellationToken cancellationToken)
    {
        InventoryBalanceRepairItem[] ordered = request.Items
            .OrderBy(item => item.WarehouseId)
            .ThenBy(item => item.MaterialId)
            .ToArray();
        (Guid WarehouseId, Guid MaterialId)[] keys =
            ordered.Select(item => (item.WarehouseId, item.MaterialId)).ToArray();
        await inventoryKeyLock.AcquireAsync(keys, cancellationToken);

        Guid[] warehouseIds = ordered.Select(item => item.WarehouseId).ToArray();
        Guid[] materialIds = ordered.Select(item => item.MaterialId).ToArray();
        List<InventoryBalance> balances = await dbContext.InventoryBalances
            .FromSqlInterpolated($$"""
                SELECT balance.*
                FROM public.inventory_balances AS balance
                INNER JOIN unnest({{warehouseIds}}, {{materialIds}})
                    AS requested(warehouse_id, material_id)
                    ON requested.warehouse_id = balance.warehouse_id
                    AND requested.material_id = balance.material_id
                ORDER BY balance.warehouse_id, balance.material_id
                FOR UPDATE OF balance
                """)
            .ToListAsync(cancellationToken);
        var balanceByKey = balances.ToDictionary(balance => (balance.WarehouseId, balance.MaterialId));

        List<LedgerTotal> totals = await dbContext.Database.SqlQuery<LedgerTotal>($$"""
                SELECT requested.warehouse_id,
                       requested.material_id,
                       COALESCE(SUM(movement.quantity_delta), 0)::numeric AS quantity,
                       COUNT(movement.id)::bigint AS movement_count
                FROM unnest({{warehouseIds}}, {{materialIds}})
                    AS requested(warehouse_id, material_id)
                LEFT JOIN public.stock_movements AS movement
                    ON movement.warehouse_id = requested.warehouse_id
                    AND movement.material_id = requested.material_id
                GROUP BY requested.warehouse_id, requested.material_id
                """)
            .ToListAsync(cancellationToken);
        var totalByKey = totals.ToDictionary(
            total => (total.WarehouseId, total.MaterialId),
            total => (total.Quantity, total.MovementCount));

        foreach (InventoryBalanceRepairItem item in ordered)
        {
            (Guid WarehouseId, Guid MaterialId) key = (item.WarehouseId, item.MaterialId);
            balanceByKey.TryGetValue(key, out InventoryBalance? balance);
            decimal? cached = balance?.Quantity;
            int? rowVersion = balance?.RowVersion;
            (decimal ledger, long movementCount) = totalByKey.GetValueOrDefault(key);

            if (cached != item.ExpectedCachedQuantity ||
                rowVersion != item.ExpectedRowVersion ||
                ledger != item.ExpectedLedgerQuantity ||
                Classify(cached, ledger, movementCount) != item.Kind)
            {
                return Result.Failure<InventoryBalanceRepairResult>(RepairErrors.StalePreview);
            }

            if (ledger < 0)
            {
                return Result.Failure<InventoryBalanceRepairResult>(RepairErrors.NegativeLedger);
            }

            if (cached == ledger)
            {
                return Result.Failure<InventoryBalanceRepairResult>(RepairErrors.StalePreview);
            }
        }

        DateTime now = dateTimeProvider.UtcNow;
        var repaired = new List<InventoryBalanceRepairedItem>(ordered.Length);
        foreach (InventoryBalanceRepairItem item in ordered)
        {
            (Guid WarehouseId, Guid MaterialId) key = (item.WarehouseId, item.MaterialId);
            (decimal ledger, _) = totalByKey.GetValueOrDefault(key);
            balanceByKey.TryGetValue(key, out InventoryBalance? balance);
            decimal? before = balance?.Quantity;

            if (balance is null)
            {
                balance = InventoryBalance.CreateZero(Guid.NewGuid(), item.WarehouseId, item.MaterialId, now);
                dbContext.InventoryBalances.Add(balance);
            }

            Result setResult = balance.SetQuantity(ledger, now);
            if (setResult.IsFailure)
            {
                return Result.Failure<InventoryBalanceRepairResult>(setResult.Error);
            }

            auditContext.RecordSynthetic(new AuditSyntheticSubject(
                balance.Id,
                "InventoryBalance",
                request.ActorId,
                AuditActions.Update,
                "RepairInventoryBalances",
                JsonSerializer.Serialize(new
                {
                    reason,
                    beforeQuantity = before,
                    afterQuantity = ledger
                })));

            repaired.Add(new InventoryBalanceRepairedItem(
                item.WarehouseId, item.MaterialId, before, ledger, balance.RowVersion));
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure<InventoryBalanceRepairResult>(RepairErrors.StalePreview);
        }
        return Result.Success(new InventoryBalanceRepairResult(repaired));
    }

    private static InventoryBalanceMismatchKind? Classify(decimal? cached, decimal ledger, long movementCount)
    {
        if (ledger < 0)
        {
            return InventoryBalanceMismatchKind.NegativeLedgerSum;
        }

        if (cached is null && movementCount > 0)
        {
            return InventoryBalanceMismatchKind.MissingCacheRow;
        }

        if (movementCount == 0 && cached != 0)
        {
            return InventoryBalanceMismatchKind.OrphanCacheRow;
        }

        if (cached is null || cached == ledger)
        {
            return null;
        }

        return InventoryBalanceMismatchKind.Drifted;
    }

    private sealed record LedgerTotal(Guid WarehouseId, Guid MaterialId, decimal Quantity, long MovementCount);

    private static class RepairErrors
    {
        public static Error InvalidRequest(string detail) => Error.Failure(
            "InventoryBalances.Repair.InvalidRequest", detail);

        public static readonly Error AuditActorMissing = Error.Failure(
            "InventoryBalances.Repair.AuditActorMissing",
            "لا يمكن تنفيذ الإصلاح دون سياق تدقيق مرتبط بالفاعل المصادق عليه.");

        public static readonly Error StalePreview = Error.Conflict(
            "InventoryBalances.Repair.StalePreview",
            "تغيّرت البيانات منذ المعاينة؛ أعد الفحص قبل الإصلاح.");

        public static readonly Error NegativeLedger = Error.Problem(
            "InventoryBalances.Repair.UnrepairableNegativeLedger",
            "مجموع دفتر الحركات سالب ولا يمكن إصلاحه بهذه العملية.");
    }
}
