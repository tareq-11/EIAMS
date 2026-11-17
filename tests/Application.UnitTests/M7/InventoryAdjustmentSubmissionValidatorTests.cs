using Application.Abstractions.Warehouses;
using Application.InventoryAdjustments;
using Application.UnitTests.Abstractions;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLineAssetSelections;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.InventoryCounts;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SharedKernel;
using Shouldly;

namespace Application.UnitTests.M7;

/// <summary>
/// Focused coverage for the BDM v1.2.0 three-purpose routing inside
/// <see cref="InventoryAdjustmentSubmissionValidator"/>: CountVariance keeps the closed-count
/// variance match, DirectCorrection runs the plain quantity path and forbids a count link,
/// and Disposal keeps its dedicated branch.
/// </summary>
public sealed class InventoryAdjustmentSubmissionValidatorTests : BaseHandlerTest
{
    private static readonly DateTime PlannedAtUtc = new(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task DirectCorrection_WithMatchingLines_Should_Succeed()
    {
        await using TestDbContext context = CreateDbContext();
        TestFixture fixture = await CreateAdjustmentAsync(
            context, AdjustmentKind.DirectCorrection, quantity: 2m, difference: -2m, reason: "Damaged stock");

        Result result = await CreateValidator(context).ValidateAsync(
            fixture.Document, [fixture.Line], CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task DirectCorrection_WithCountLink_Should_BeRejected()
    {
        await using TestDbContext context = CreateDbContext();
        TestFixture fixture = await CreateAdjustmentAsync(
            context, AdjustmentKind.DirectCorrection, quantity: 2m, difference: -2m, reason: "Damaged stock");

        // The domain invariant forbids this shape, so the corrupted row is produced through the
        // EF change tracker to pin the validator's own guard.
        InventoryAdjustment adjustment = await context.InventoryAdjustments
            .SingleAsync(item => item.Id == fixture.Document.Id);
        context.Entry(adjustment).Property(item => item.CountId).CurrentValue = Guid.NewGuid();
        await context.SaveChangesAsync();

        Result result = await CreateValidator(context).ValidateAsync(
            fixture.Document, [fixture.Line], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("InventoryAdjustments.CountIdForbidden");
    }

    [Fact]
    public async Task CountVariance_WithClosedCount_Should_MatchTheClosedCountVariance()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid unitId) = await CreateMaterialAsync(context);
        InventoryCount count = await CreateCountAsync(context, closed: true);
        InventoryCountLine countLine = InventoryCountLine.Create(
            Guid.NewGuid(), count.Id, materialId, null, snapshotQuantity: 2m).Value;
        countLine.RecordActual(0m).IsSuccess.ShouldBeTrue();
        countLine.SetVarianceReason("Damaged while counting").IsSuccess.ShouldBeTrue();
        context.InventoryCountLines.Add(countLine);
        await context.SaveChangesAsync();

        TestFixture fixture = await CreateAdjustmentAsync(
            context, AdjustmentKind.CountVariance, quantity: 2m, difference: -2m,
            reason: "Damaged while counting", materialId, unitId, count);

        Result result = await CreateValidator(context).ValidateAsync(
            fixture.Document, [fixture.Line], CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task CountVariance_WithCountNotClosed_Should_BeRejected()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid unitId) = await CreateMaterialAsync(context);
        InventoryCount count = await CreateCountAsync(context, closed: false);

        TestFixture fixture = await CreateAdjustmentAsync(
            context, AdjustmentKind.CountVariance, quantity: 2m, difference: -2m,
            reason: "Damaged while counting", materialId, unitId, count);

        Result result = await CreateValidator(context).ValidateAsync(
            fixture.Document, [fixture.Line], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("InventoryAdjustments.CountSourceDrifted");
    }

    [Fact]
    public async Task CountVariance_WithLinesDriftingFromTheCount_Should_BeRejected()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid unitId) = await CreateMaterialAsync(context);
        InventoryCount count = await CreateCountAsync(context, closed: true);
        InventoryCountLine countLine = InventoryCountLine.Create(
            Guid.NewGuid(), count.Id, materialId, null, snapshotQuantity: 2m).Value;
        countLine.RecordActual(1m).IsSuccess.ShouldBeTrue();
        countLine.SetVarianceReason("Different variance").IsSuccess.ShouldBeTrue();
        context.InventoryCountLines.Add(countLine);
        await context.SaveChangesAsync();

        TestFixture fixture = await CreateAdjustmentAsync(
            context, AdjustmentKind.CountVariance, quantity: 2m, difference: -2m,
            reason: "Damaged while counting", materialId, unitId, count);

        Result result = await CreateValidator(context).ValidateAsync(
            fixture.Document, [fixture.Line], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("InventoryAdjustments.CountSourceDrifted");
    }

    [Fact]
    public async Task Disposal_WithEligibleInStockAsset_Should_Succeed()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid unitId) = await CreateMaterialAsync(context);
        TestFixture fixture = await CreateAdjustmentAsync(
            context, AdjustmentKind.Disposal, quantity: 1m, difference: -1m,
            reason: "Unserviceable asset", materialId, unitId, isAssetLine: true);

        Asset asset = fixture.Asset!;
        context.AssetCurrentStatuses.Add(new AssetCurrentStatusView
        {
            AssetId = asset.Id,
            MaterialId = asset.MaterialId,
            AssetNumber = asset.AssetNumber,
            CurrentStatus = AssetCurrentStatus.InStock
        });
        await context.SaveChangesAsync();

        Result result = await CreateValidator(context).ValidateAsync(
            fixture.Document, [fixture.Line], CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    private static InventoryAdjustmentSubmissionValidator CreateValidator(TestDbContext context)
    {
        ICapabilityCheckService capabilityCheckService = Substitute.For<ICapabilityCheckService>();
        capabilityCheckService.EnsureAllowedAsync(
                Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<OperationType>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        return new InventoryAdjustmentSubmissionValidator(context, capabilityCheckService);
    }

    private static async Task<(Guid MaterialId, Guid UnitId)> CreateMaterialAsync(TestDbContext context)
    {
        var materialDomainId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        var unitId = Guid.NewGuid();

        context.MaterialDomains.Add(MaterialDomain.Create(
            materialDomainId, "General supplies", $"MD-{Guid.NewGuid():N}"));
        context.MaterialCategories.Add(MaterialCategory.Create(
            categoryId, materialDomainId, null, "General", $"MC-{Guid.NewGuid():N}"));
        context.MaterialFamilies.Add(MaterialFamily.Create(
            familyId, categoryId, "General family", $"MF-{Guid.NewGuid():N}"));
        context.Materials.Add(Material.Create(
            materialId, familyId, unitId, "Raw material", null, $"M-{Guid.NewGuid():N}",
            MaterialKind.Consumable, TrackingType.Quantity, false, null));
        await context.SaveChangesAsync();
        return (materialId, unitId);
    }

    private async Task<InventoryCount> CreateCountAsync(TestDbContext context, bool closed)
    {
        InventoryCount count = InventoryCount.Plan(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            InventoryCountType.Scheduled, InventoryCountScopeType.EntireWarehouse, null,
            FreezePolicy.NoFreeze, PlannedAtUtc, "Unplanned audit sweep").Value;
        count.Start(PlannedAtUtc.AddMinutes(5)).IsSuccess.ShouldBeTrue();
        if (closed)
        {
            count.Complete(PlannedAtUtc.AddMinutes(10), true).IsSuccess.ShouldBeTrue();
            count.Close(PlannedAtUtc.AddMinutes(15), true).IsSuccess.ShouldBeTrue();
        }

        context.InventoryCounts.Add(count);
        await context.SaveChangesAsync();
        return count;
    }

    private async Task<TestFixture> CreateAdjustmentAsync(
        TestDbContext context,
        AdjustmentKind kind,
        decimal quantity,
        decimal difference,
        string reason,
        Guid? materialId = null,
        Guid? unitId = null,
        InventoryCount? count = null,
        bool isAssetLine = false)
    {
        if (materialId is null || unitId is null)
        {
            (materialId, unitId) = await CreateMaterialAsync(context);
        }

        var warehouseId = Guid.NewGuid();
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), warehouseId, DocumentType.Adjustment, $"ADJ-{Guid.NewGuid():N}");
        Result<InventoryAdjustment> adjustment = InventoryAdjustment.Create(
            document.Id, count?.Id, kind, "Adjustment reason");
        adjustment.IsSuccess.ShouldBeTrue();
        context.WarehouseDocuments.Add(document);
        context.InventoryAdjustments.Add(adjustment.Value);

        Result<DocumentLine> line = DocumentLine.Create(
            Guid.NewGuid(), document.Id, materialId.Value,
            isAssetLine ? DocumentLineType.Asset : DocumentLineType.Normal,
            quantity, unitId.Value, quantity, null, null, null);
        line.IsSuccess.ShouldBeTrue();
        context.DocumentLines.Add(line.Value);

        Result<AdjustmentLine> detail = AdjustmentLine.Create(line.Value.Id, document.Id, difference, reason);
        detail.IsSuccess.ShouldBeTrue();
        context.AdjustmentLines.Add(detail.Value);

        Asset? asset = null;
        if (isAssetLine)
        {
            asset = Asset.CreateReceived(
                Guid.NewGuid(), materialId.Value, warehouseId, Guid.NewGuid(),
                $"AN-{Guid.NewGuid():N}", DateOnly.FromDateTime(PlannedAtUtc)).Value;
            context.Assets.Add(asset);
            context.DocumentLineAssetSelections.Add(DocumentLineAssetSelection.Create(
                Guid.NewGuid(), document.Id, line.Value.Id, asset.Id).Value);
        }

        await context.SaveChangesAsync();
        return new TestFixture(document, line.Value, asset);
    }

    private sealed record TestFixture(WarehouseDocument Document, DocumentLine Line, Asset? Asset);
}
