using Application.Abstractions.Posting;
using Application.InventoryBalances.Reconciliation;
using Domain.Common;
using Domain.DocumentAttachments;
using Domain.DocumentLines;
using Domain.InventoryBalances;
using Domain.Materials;
using Domain.ReceivingInfos;
using Domain.StockMovements;
using Domain.WarehouseCapabilities;
using Domain.WarehouseCapabilityOperations;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Database;
using Infrastructure.Ledger.Reconciliation;
using IntegrationTests.Regression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace IntegrationTests.InventoryBalances.Reconciliation;

// Exercises the read-only reconciliation core against a real (Testcontainers)
// PostgreSQL database, following the direct-manipulation patterns of
// InventoryLedgerRecoveryIntegrationTests: post genuine receipts through the
// coordinator, then corrupt the balance cache directly to manufacture drift.
[Collection(nameof(IntegrationTestCollection))]
public sealed class InventoryBalanceReconcilerIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public InventoryBalanceReconcilerIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task Reconcile_ShouldClassifyEveryMismatchKind_WithExactDecimalsAndCorrectCounts()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        Guid wh3 = await CreateWarehouseWithReceivingCapabilityAsync(seed);
        Guid matNew = await CreateMaterialAsync(seed);
        Guid matNew2 = await CreateMaterialAsync(seed);

        // A: drifted — posted 10.125, cache corrupted to 900.
        await PostReceiptAsync(seed, seed.WarehouseId, seed.NormalMaterialId, 10.125m);
        await SetBalanceQuantityAsync(seed.WarehouseId, seed.NormalMaterialId, 900m);

        // B: orphan — balance row with quantity 12 and no ledger movements.
        await AddBalanceAsync(seed.WarehouseId, seed.AssetMaterialId, 12m);

        // C: missing cache row — posted 4, then the balance row is deleted.
        await PostReceiptAsync(seed, seed.DestinationWarehouseId, seed.NormalMaterialId, 4m);
        await DeleteBalanceAsync(seed.DestinationWarehouseId, seed.NormalMaterialId);

        // D: orphan zero — balance row 0 with no movements (matched, informational only).
        await AddBalanceAsync(seed.DestinationWarehouseId, seed.AssetMaterialId, 0m);

        // E: matched — posted 7.5 and left untouched.
        await PostReceiptAsync(seed, wh3, seed.NormalMaterialId, 7.5m);

        // F: negative ledger — posted +2, then an injected -5 movement makes the sum -3.
        (Guid fDocumentId, Guid fLineId) = await PostReceiptAsync(seed, wh3, matNew, 2m);
        await InjectMovementAsync(seed, wh3, matNew, fDocumentId, fLineId, MovementType.Issue, -5m);

        // G: exact-decimal drift — posted 1.005, cache nudged to 1.006.
        await PostReceiptAsync(seed, seed.DestinationWarehouseId, matNew2, 1.005m);
        await SetBalanceQuantityAsync(seed.DestinationWarehouseId, matNew2, 1.006m);

        InventoryBalanceReconciliationResult result = await ReconcileAsync(
            [seed.WarehouseId, seed.DestinationWarehouseId, wh3], page: 1, pageSize: 500);

        result.Summary.TotalKeysCompared.ShouldBe(7);
        result.Summary.MatchedCount.ShouldBe(2);
        result.Summary.MismatchCount.ShouldBe(5);
        result.Summary.NegativeLedgerSumCount.ShouldBe(1);
        result.Summary.OrphanZeroCount.ShouldBe(1);
        result.Items.Count.ShouldBe(5);

        // Deterministic (WarehouseId, MaterialId) ordering.
        result.Items
            .Select(item => (item.WarehouseId, item.MaterialId))
            .ShouldBe(result.Items
                .Select(item => (item.WarehouseId, item.MaterialId))
                .OrderBy(key => key.WarehouseId)
                .ThenBy(key => key.MaterialId)
                .ToArray());

        var byKey = result.Items.ToDictionary(item => (item.WarehouseId, item.MaterialId));

        InventoryBalanceMismatch drifted = byKey[(seed.WarehouseId, seed.NormalMaterialId)];
        drifted.Kind.ShouldBe(InventoryBalanceMismatchKind.Drifted);
        drifted.BalanceId.ShouldNotBeNull();
        drifted.CachedQuantity.ShouldBe(900m);
        drifted.LedgerQuantity.ShouldBe(10.125m);
        drifted.Difference.ShouldBe(-889.875m);
        drifted.MovementCount.ShouldBe(1);
        drifted.BalanceRowVersion.ShouldNotBeNull();
        drifted.LastMovementPostedAtUtc.ShouldNotBeNull();

        InventoryBalanceMismatch orphan = byKey[(seed.WarehouseId, seed.AssetMaterialId)];
        orphan.Kind.ShouldBe(InventoryBalanceMismatchKind.OrphanCacheRow);
        orphan.CachedQuantity.ShouldBe(12m);
        orphan.LedgerQuantity.ShouldBe(0m);
        orphan.Difference.ShouldBe(-12m);
        orphan.MovementCount.ShouldBe(0);
        orphan.LastMovementPostedAtUtc.ShouldBeNull();

        InventoryBalanceMismatch missing = byKey[(seed.DestinationWarehouseId, seed.NormalMaterialId)];
        missing.Kind.ShouldBe(InventoryBalanceMismatchKind.MissingCacheRow);
        missing.BalanceId.ShouldBeNull();
        missing.CachedQuantity.ShouldBeNull();
        missing.BalanceRowVersion.ShouldBeNull();
        missing.LedgerQuantity.ShouldBe(4m);
        missing.Difference.ShouldBe(4m);
        missing.MovementCount.ShouldBe(1);

        InventoryBalanceMismatch negative = byKey[(wh3, matNew)];
        negative.Kind.ShouldBe(InventoryBalanceMismatchKind.NegativeLedgerSum);
        negative.CachedQuantity.ShouldBe(2m);
        negative.LedgerQuantity.ShouldBe(-3m);
        negative.Difference.ShouldBe(-5m);
        negative.MovementCount.ShouldBe(2);

        InventoryBalanceMismatch exactDecimal = byKey[(seed.DestinationWarehouseId, matNew2)];
        exactDecimal.Kind.ShouldBe(InventoryBalanceMismatchKind.Drifted);
        exactDecimal.LedgerQuantity.ShouldBe(1.005m);
        exactDecimal.CachedQuantity.ShouldBe(1.006m);
        exactDecimal.Difference.ShouldBe(-0.001m);

        byKey.ContainsKey((seed.DestinationWarehouseId, seed.AssetMaterialId)).ShouldBeFalse();
        byKey.ContainsKey((wh3, seed.NormalMaterialId)).ShouldBeFalse();
    }

    [Fact]
    public async Task Reconcile_ShouldRespectWarehouseIsolation()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);

        await PostReceiptAsync(seed, seed.WarehouseId, seed.NormalMaterialId, 10m);
        await SetBalanceQuantityAsync(seed.WarehouseId, seed.NormalMaterialId, 42m);
        await PostReceiptAsync(seed, seed.DestinationWarehouseId, seed.NormalMaterialId, 3m);
        await SetBalanceQuantityAsync(seed.DestinationWarehouseId, seed.NormalMaterialId, 9m);

        InventoryBalanceReconciliationResult sourceOnly = await ReconcileAsync(
            [seed.WarehouseId], page: 1, pageSize: 100);

        sourceOnly.Summary.TotalKeysCompared.ShouldBe(1);
        sourceOnly.Summary.MismatchCount.ShouldBe(1);
        sourceOnly.Items.Count.ShouldBe(1);
        sourceOnly.Items[0].WarehouseId.ShouldBe(seed.WarehouseId);
        sourceOnly.Items[0].CachedQuantity.ShouldBe(42m);
        sourceOnly.Items[0].LedgerQuantity.ShouldBe(10m);

        InventoryBalanceReconciliationResult destinationOnly = await ReconcileAsync(
            [seed.DestinationWarehouseId], page: 1, pageSize: 100);

        destinationOnly.Summary.TotalKeysCompared.ShouldBe(1);
        destinationOnly.Items.Count.ShouldBe(1);
        destinationOnly.Items[0].WarehouseId.ShouldBe(seed.DestinationWarehouseId);
        destinationOnly.Items[0].CachedQuantity.ShouldBe(9m);
        destinationOnly.Items[0].LedgerQuantity.ShouldBe(3m);
    }

    [Fact]
    public async Task Reconcile_ShouldNotWriteAnything()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);

        await PostReceiptAsync(seed, seed.WarehouseId, seed.NormalMaterialId, 10m);
        await SetBalanceQuantityAsync(seed.WarehouseId, seed.NormalMaterialId, 77m);
        await PostReceiptAsync(seed, seed.DestinationWarehouseId, seed.NormalMaterialId, 5m);
        await DeleteBalanceAsync(seed.DestinationWarehouseId, seed.NormalMaterialId);

        (List<(Guid Id, decimal Quantity, int RowVersion, DateTime? UpdatedAtUtc)> Balances, Guid[] MovementIds) before =
            await CaptureStateAsync([seed.WarehouseId, seed.DestinationWarehouseId]);

        InventoryBalanceReconciliationResult result = await ReconcileAsync(
            [seed.WarehouseId, seed.DestinationWarehouseId], page: 1, pageSize: 100);

        result.Summary.MismatchCount.ShouldBe(2);

        (List<(Guid Id, decimal Quantity, int RowVersion, DateTime? UpdatedAtUtc)> Balances, Guid[] MovementIds) after =
            await CaptureStateAsync([seed.WarehouseId, seed.DestinationWarehouseId]);

        after.Balances.ShouldBe(before.Balances);
        after.MovementIds.ShouldBe(before.MovementIds);
    }

    [Fact]
    public async Task Reconcile_MatchedOnlyScope_ShouldReturnNoItemsWithCorrectCounts()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);

        await PostReceiptAsync(seed, seed.WarehouseId, seed.NormalMaterialId, 6m);

        InventoryBalanceReconciliationResult result = await ReconcileAsync(
            [seed.WarehouseId], page: 1, pageSize: 100);

        result.Items.Count.ShouldBe(0);
        result.Summary.TotalKeysCompared.ShouldBe(1);
        result.Summary.MatchedCount.ShouldBe(1);
        result.Summary.MismatchCount.ShouldBe(0);
        result.Summary.NegativeLedgerSumCount.ShouldBe(0);
        result.Summary.OrphanZeroCount.ShouldBe(0);
    }

    [Fact]
    public async Task Reconcile_WarehouseWithoutAnyKeys_ShouldReturnZeroCounts()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        Guid emptyWarehouse = await CreateWarehouseWithReceivingCapabilityAsync(seed);

        InventoryBalanceReconciliationResult result = await ReconcileAsync(
            [emptyWarehouse], page: 1, pageSize: 100);

        result.Items.Count.ShouldBe(0);
        result.Summary.TotalKeysCompared.ShouldBe(0);
        result.Summary.MatchedCount.ShouldBe(0);
        result.Summary.MismatchCount.ShouldBe(0);
        result.Summary.NegativeLedgerSumCount.ShouldBe(0);
        result.Summary.OrphanZeroCount.ShouldBe(0);
    }

    [Fact]
    public async Task Reconcile_Paging_ShouldBeDeterministicBoundedAndCountedOnEveryPage()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        Guid extraMaterial = await CreateMaterialAsync(seed);

        await PostReceiptAsync(seed, seed.WarehouseId, seed.NormalMaterialId, 10m);
        await SetBalanceQuantityAsync(seed.WarehouseId, seed.NormalMaterialId, 11m);
        await AddBalanceAsync(seed.WarehouseId, seed.AssetMaterialId, 5m);
        await PostReceiptAsync(seed, seed.WarehouseId, extraMaterial, 2m);
        await DeleteBalanceAsync(seed.WarehouseId, extraMaterial);

        InventoryBalanceReconciliationResult page1 = await ReconcileAsync(
            [seed.WarehouseId], page: 1, pageSize: 2);
        InventoryBalanceReconciliationResult page2 = await ReconcileAsync(
            [seed.WarehouseId], page: 2, pageSize: 2);
        InventoryBalanceReconciliationResult page3 = await ReconcileAsync(
            [seed.WarehouseId], page: 3, pageSize: 2);
        InventoryBalanceReconciliationResult whole = await ReconcileAsync(
            [seed.WarehouseId], page: 1, pageSize: 100);

        page1.Items.Count.ShouldBe(2);
        page2.Items.Count.ShouldBe(1);
        page3.Items.Count.ShouldBe(0);

        foreach (InventoryBalanceReconciliationResult page in new[] { page1, page2, page3, whole })
        {
            page.Summary.TotalKeysCompared.ShouldBe(3);
            page.Summary.MismatchCount.ShouldBe(3);
            page.Summary.MatchedCount.ShouldBe(0);
        }

        page1.Items.Concat(page2.Items)
            .Select(item => (item.WarehouseId, item.MaterialId))
            .ShouldBe(whole.Items.Select(item => (item.WarehouseId, item.MaterialId)).ToArray());
    }

    private async Task<InventoryBalanceReconciliationResult> ReconcileAsync(
        IReadOnlyCollection<Guid> warehouseIds,
        int page,
        int pageSize)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        InventoryBalanceReconciler reconciler = new(
            context,
            new EfReadOnlySnapshotTransaction(context));

        return await reconciler.ReconcileAsync(
            new InventoryBalanceReconciliationRequest(warehouseIds, page, pageSize),
            CancellationToken.None);
    }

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

    private async Task<Guid> CreateWarehouseWithReceivingCapabilityAsync(RegressionSeedData seed)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var warehouse = Warehouse.Create(
            Guid.NewGuid(), seed.SiteId, $"Recon Warehouse {Guid.NewGuid():N}",
            $"RWH-{Guid.NewGuid():N}"[..12], "Central", true, seed.OrgUnitId);
        context.Warehouses.Add(warehouse);

        var capability = WarehouseCapability.Create(Guid.NewGuid(), warehouse.Id, seed.DomainId);
        context.WarehouseCapabilities.Add(capability);
        context.WarehouseCapabilityOperations.Add(
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Receiving));

        await context.SaveChangesAsync();
        return warehouse.Id;
    }

    private async Task<Guid> CreateMaterialAsync(RegressionSeedData seed)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var material = Material.Create(
            Guid.NewGuid(),
            seed.FamilyId,
            seed.UnitOfMeasureId,
            $"Recon Material {Guid.NewGuid():N}",
            "Recon Material EN",
            $"RMAT-{Guid.NewGuid():N}"[..12],
            MaterialKind.Consumable,
            TrackingType.Quantity,
            false,
            null);
        context.Materials.Add(material);
        await context.SaveChangesAsync();
        return material.Id;
    }

    private async Task<(Guid DocumentId, Guid LineId)> PostReceiptAsync(
        RegressionSeedData seed,
        Guid warehouseId,
        Guid materialId,
        decimal quantity)
    {
        Guid documentId;
        Guid lineId;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            string suffix = Guid.NewGuid().ToString("N")[..10];
            var document = WarehouseDocument.CreateDraft(Guid.NewGuid(), warehouseId, DocumentType.Receiving, $"REC-{suffix}");
            context.WarehouseDocuments.Add(document);

            Material material = await context.Materials.SingleAsync(item => item.Id == materialId);
            DocumentLineProvenance provenance = DocumentLineProvenance.Create(
                material.CatalogVersion, material.MaterialKind, material.TrackingType, material.BaseUnitId).Value;
            DocumentLine line = DocumentLine.Create(
                Guid.NewGuid(), document.Id, materialId, DocumentLineType.Normal, quantity, null, quantity,
                null, null, null, null, provenance: provenance).Value;
            context.DocumentLines.Add(line);
            documentId = document.Id;
            lineId = line.Id;

            context.ReceivingInfos.Add(ReceivingInfo.Create(
                document.Id, "Reconciliation supplier", null, ReceivingType.Supplier).Value);

            await context.SaveChangesAsync();
            var attachment = DocumentAttachment.Create(
                Guid.NewGuid(), document.Id, AttachmentType.SignedOriginal, $"recon/{suffix}.pdf", $"{suffix}.pdf",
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

        return (documentId, lineId);
    }

    private async Task InjectMovementAsync(
        RegressionSeedData seed,
        Guid warehouseId,
        Guid materialId,
        Guid documentId,
        Guid lineId,
        MovementType movementType,
        decimal quantityDelta)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        StockMovement movement = StockMovement.Create(
            Guid.NewGuid(), warehouseId, materialId, documentId, lineId,
            movementType, quantityDelta, seed.ManagerUserId, DateTime.UtcNow).Value;
        context.StockMovements.Add(movement);
        await context.SaveChangesAsync();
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

    private async Task DeleteBalanceAsync(Guid warehouseId, Guid materialId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        int deleted = await context.InventoryBalances
            .Where(balance => balance.WarehouseId == warehouseId && balance.MaterialId == materialId)
            .ExecuteDeleteAsync();
        deleted.ShouldBe(1);
    }
}
