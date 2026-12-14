using Application.Abstractions.Posting;
using Application.InventoryBalances.Reconciliation;
using Domain.Common;
using Domain.DocumentAttachments;
using Domain.DocumentLines;
using Domain.InventoryBalances;
using Domain.Materials;
using Domain.ReceivingInfos;
using Domain.WarehouseDocuments;
using Infrastructure.Database;
using Infrastructure.Ledger.Reconciliation;
using IntegrationTests.Regression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace IntegrationTests.InventoryBalances.Reconciliation;

// Exercises the periodic verification worker against a real (Testcontainers)
// PostgreSQL database. Totals are asserted as deltas against a baseline cycle
// because the shared collection database accumulates warehouses from other
// tests; the deltas prove batching covers every warehouse exactly once with
// no double-counted or truncated totals.
[Collection(nameof(IntegrationTestCollection))]
public sealed class InventoryBalanceVerificationWorkerIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public InventoryBalanceVerificationWorkerIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task RunCycle_ShouldSummarizeAllWarehousesInSingleWarehouseBatchesWithoutWriting()
    {
        using InventoryBalanceVerificationWorker worker = CreateWorker(
            new InventoryBalanceVerificationOptions { WarehouseBatchSize = 1 });

        InventoryBalanceVerificationCycleResult baseline = await worker.RunCycleAsync(CancellationToken.None);
        baseline.Totals.ShouldNotBeNull();

        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await PostReceiptAsync(seed, seed.WarehouseId, seed.NormalMaterialId, 10m);
        await SetBalanceQuantityAsync(seed.WarehouseId, seed.NormalMaterialId, 42m);
        await PostReceiptAsync(seed, seed.DestinationWarehouseId, seed.NormalMaterialId, 3m);
        await AddBalanceAsync(seed.DestinationWarehouseId, seed.AssetMaterialId, 0m);

        (List<(Guid Id, decimal Quantity, int RowVersion, DateTime? UpdatedAtUtc)> Balances, Guid[] MovementIds) before =
            await CaptureStateAsync([seed.WarehouseId, seed.DestinationWarehouseId]);

        InventoryBalanceVerificationCycleResult completed = await worker.RunCycleAsync(CancellationToken.None);
        (List<(Guid Id, decimal Quantity, int RowVersion, DateTime? UpdatedAtUtc)> Balances, Guid[] MovementIds) after =
            await CaptureStateAsync([seed.WarehouseId, seed.DestinationWarehouseId]);

        completed.Outcome.ShouldBe(InventoryBalanceVerificationWorker.SucceededWithFindingsOutcome);
        completed.Totals.ShouldNotBeNull();
        completed.Totals.WarehouseCount.ShouldBe(baseline.Totals.WarehouseCount + 2);
        completed.Totals.BatchCount.ShouldBe(completed.Totals.WarehouseCount);
        completed.Totals.TotalKeysCompared.ShouldBe(baseline.Totals.TotalKeysCompared + 3);
        completed.Totals.MatchedCount.ShouldBe(baseline.Totals.MatchedCount + 2);
        completed.Totals.MismatchCount.ShouldBe(baseline.Totals.MismatchCount + 1);
        completed.Totals.NegativeLedgerSumCount.ShouldBe(baseline.Totals.NegativeLedgerSumCount);
        completed.Totals.OrphanZeroCount.ShouldBe(baseline.Totals.OrphanZeroCount + 1);

        after.Balances.ShouldBe(before.Balances);
        after.MovementIds.ShouldBe(before.MovementIds);
    }

    [Fact]
    public async Task RunCycle_ShouldSkipWhenAnotherSessionHoldsTheAdvisoryLock()
    {
        int lockKey = new InventoryBalanceVerificationOptions().AdvisoryLockKey;
        await using AsyncServiceScope lockScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext lockContext = lockScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await lockContext.Database.OpenConnectionAsync(CancellationToken.None);
        try
        {
            await lockContext.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_lock({0})", new object[] { lockKey }, CancellationToken.None);

            using InventoryBalanceVerificationWorker worker = CreateWorker(new InventoryBalanceVerificationOptions());

            InventoryBalanceVerificationCycleResult result = await worker.RunCycleAsync(CancellationToken.None);

            result.Outcome.ShouldBe(InventoryBalanceVerificationWorker.SkippedLockOutcome);
            result.Totals.ShouldBeNull();
        }
        finally
        {
            await lockContext.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_unlock({0})", new object[] { lockKey }, CancellationToken.None);
            await lockContext.Database.CloseConnectionAsync();
        }
    }

    [Fact]
    public async Task RunCycle_WithCancelledToken_ShouldReturnCancelledWithoutWriting()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        await PostReceiptAsync(seed, seed.WarehouseId, seed.NormalMaterialId, 10m);
        await SetBalanceQuantityAsync(seed.WarehouseId, seed.NormalMaterialId, 42m);

        (List<(Guid Id, decimal Quantity, int RowVersion, DateTime? UpdatedAtUtc)> Balances, Guid[] MovementIds) before =
            await CaptureStateAsync([seed.WarehouseId]);

        using InventoryBalanceVerificationWorker worker = CreateWorker(new InventoryBalanceVerificationOptions());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        InventoryBalanceVerificationCycleResult result = await worker.RunCycleAsync(cancelled.Token);
        (List<(Guid Id, decimal Quantity, int RowVersion, DateTime? UpdatedAtUtc)> Balances, Guid[] MovementIds) after =
            await CaptureStateAsync([seed.WarehouseId]);

        result.Outcome.ShouldBe(InventoryBalanceVerificationWorker.CancelledOutcome);
        result.Totals.ShouldBeNull();
        after.Balances.ShouldBe(before.Balances);
        after.MovementIds.ShouldBe(before.MovementIds);
    }

    [Fact]
    public async Task RunCycle_WhenResolutionFails_ShouldReturnFailedOutcomeInsteadOfThrowing()
    {
        var throwingFactory = new ThrowingServiceScopeFactory();
        using InventoryBalanceVerificationWorker worker = CreateWorker(
            new InventoryBalanceVerificationOptions(), throwingFactory);

        InventoryBalanceVerificationCycleResult result = await worker.RunCycleAsync(CancellationToken.None);

        result.Outcome.ShouldBe(InventoryBalanceVerificationWorker.FailedOutcome);
        result.Totals.ShouldBeNull();
    }

    [Fact]
    public async Task StartAsync_InTestingEnvironment_ShouldNeverTouchTheScopeFactory()
    {
        var throwingFactory = new ThrowingServiceScopeFactory();
        using InventoryBalanceVerificationWorker worker = CreateWorker(
            new InventoryBalanceVerificationOptions { InitialDelay = TimeSpan.Zero },
            throwingFactory,
            environmentName: "Testing");

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(50, CancellationToken.None);
            throwingFactory.ScopesCreated.ShouldBe(0);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void DependencyInjection_ShouldRegisterReconcilerWorkerAndValidatedDefaults()
    {
        IInventoryBalanceReconciler reconciler =
            factory.Services.GetRequiredService<IInventoryBalanceReconciler>();
        reconciler.ShouldNotBeNull();

        IEnumerable<IHostedService> hostedServices =
            factory.Services.GetServices<IHostedService>();
        hostedServices.ShouldContain(service => service is InventoryBalanceVerificationWorker);

        InventoryBalanceVerificationOptions options =
            factory.Services.GetRequiredService<IOptions<InventoryBalanceVerificationOptions>>().Value;
        options.Enabled.ShouldBeTrue();
        options.Interval.ShouldBe(TimeSpan.FromDays(1));
        options.InitialDelay.ShouldBeGreaterThan(TimeSpan.Zero);
        options.AdvisoryLockKey.ShouldBe(90_421_003);
    }

    private InventoryBalanceVerificationWorker CreateWorker(
        InventoryBalanceVerificationOptions options,
        IServiceScopeFactory? scopeFactory = null,
        string environmentName = "Production") =>
        new(
            scopeFactory ?? factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options),
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = environmentName },
            NullLogger<InventoryBalanceVerificationWorker>.Instance);

    private async Task<(List<(Guid Id, decimal Quantity, int RowVersion, DateTime? UpdatedAtUtc)> Balances, Guid[] MovementIds)>
        CaptureStateAsync(IReadOnlyCollection<Guid> warehouseIds)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        List<(Guid Id, decimal Quantity, int RowVersion, DateTime? UpdatedAtUtc)> balances =
            await context.InventoryBalances.AsNoTracking()
            .Where(balance => warehouseIds.Contains(balance.WarehouseId))
            .OrderBy(balance => balance.Id)
            .Select(balance => new ValueTuple<Guid, decimal, int, DateTime?>(
                balance.Id, balance.Quantity, balance.RowVersion, balance.UpdatedAtUtc))
            .ToListAsync();

        Guid[] movementIds = await context.StockMovements.AsNoTracking()
            .Where(movement => warehouseIds.Contains(movement.WarehouseId))
            .Select(movement => movement.Id)
            .OrderBy(id => id)
            .ToArrayAsync();

        return (balances, movementIds);
    }

    private async Task PostReceiptAsync(
        RegressionSeedData seed,
        Guid warehouseId,
        Guid materialId,
        decimal quantity)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var document = WarehouseDocument.CreateDraft(Guid.NewGuid(), warehouseId, DocumentType.Receiving, $"REC-{suffix}");
        context.WarehouseDocuments.Add(document);

        Material material = await context.Materials.SingleAsync(item => item.Id == materialId);
        DocumentLineProvenance provenance = DocumentLineProvenance.Create(
            material.CatalogVersion, material.MaterialKind, material.TrackingType, material.BaseUnitId).Value;
        context.DocumentLines.Add(DocumentLine.Create(
            Guid.NewGuid(), document.Id, materialId, DocumentLineType.Normal, quantity, null, quantity,
            null, null, null, null, provenance: provenance).Value);

        context.ReceivingInfos.Add(ReceivingInfo.Create(
            document.Id, "Verification supplier", null, ReceivingType.Supplier).Value);

        await context.SaveChangesAsync();
        var attachment = DocumentAttachment.Create(
            Guid.NewGuid(), document.Id, AttachmentType.SignedOriginal, $"verify/{suffix}.pdf", $"{suffix}.pdf",
            "application/pdf", 16, suffix, seed.KeeperUserId, DateTime.UtcNow);
        context.DocumentAttachments.Add(attachment);
        await context.SaveChangesAsync();
        document.SetSignedCopy(attachment.Id).IsSuccess.ShouldBeTrue();
        document.UpdatePaperReference($"REC-PAPER-{suffix}", DateTime.UtcNow.Year).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();

        await using AsyncServiceScope postingScope = factory.Services.CreateAsyncScope();
        IDocumentPostingCoordinator coordinator = postingScope.ServiceProvider
            .GetRequiredService<IDocumentPostingCoordinator>();
        Result<PostingOutcome> post = await coordinator.PostAsync(
            document.Id, document.RowVersion, seed.ManagerUserId, CancellationToken.None);
        post.IsSuccess.ShouldBeTrue(post.IsFailure ? post.Error.ToString() : null);
    }

    private async Task SetBalanceQuantityAsync(Guid warehouseId, Guid materialId, decimal quantity)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        InventoryBalance balance = await context.InventoryBalances.SingleAsync(
            item => item.WarehouseId == warehouseId && item.MaterialId == materialId);
        balance.SetQuantity(quantity, DateTime.UtcNow).IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
    }

    private async Task AddBalanceAsync(Guid warehouseId, Guid materialId, decimal quantity)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var balance = InventoryBalance.CreateZero(Guid.NewGuid(), warehouseId, materialId, DateTime.UtcNow);
        balance.SetQuantity(quantity, DateTime.UtcNow).IsSuccess.ShouldBeTrue();
        context.InventoryBalances.Add(balance);
        await context.SaveChangesAsync();
    }

    private sealed class ThrowingServiceScopeFactory : IServiceScopeFactory
    {
        public int ScopesCreated { get; private set; }

        public IServiceScope CreateScope()
        {
            ScopesCreated++;
            return new ThrowingScope(new ThrowingServiceProvider());
        }

        private sealed class ThrowingScope(IServiceProvider serviceProvider) : IServiceScope
        {
            public IServiceProvider ServiceProvider => serviceProvider;

            public void Dispose()
            {
            }
        }

        private sealed class ThrowingServiceProvider : IServiceProvider
        {
            public object? GetService(Type serviceType) =>
                throw new InvalidOperationException("Simulated resolution failure.");
        }
    }
}
