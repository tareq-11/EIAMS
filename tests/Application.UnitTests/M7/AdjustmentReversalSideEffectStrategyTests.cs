using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.InventoryCounts;
using Domain.WarehouseDocuments;
using Infrastructure.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;
using Shouldly;

namespace Application.UnitTests.M7;

/// <summary>
/// D-ADJ-02 coverage for the adjustment reversal side effect: the posted reversal must become a
/// first-class adjustment (inventory_adjustments row) even when its source is a CountVariance.
/// The reversal is deliberately a DirectCorrection with CountId null — CountVariance would require
/// the source count, and count_id is unique, already claimed by the source adjustment.
/// </summary>
public sealed class AdjustmentReversalSideEffectStrategyTests : BaseHandlerTest
{
    private static readonly DateTime PostedAtUtc = new(2026, 10, 19, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ApplyAsync_Should_DirectCorrectionReversal_WithoutCountId_ForCountVarianceSource()
    {
        await using TestDbContext context = CreateDbContext();
        Guid countId = SeedClosedCount(context);
        (WarehouseDocument source, DocumentLine sourceLine, _) =
            CreatePostedAdjustment(context, Guid.NewGuid(), countId, difference: 2m);
        await context.SaveChangesAsync();

        WarehouseDocument reversal = CreateReversal(context, source, sourceLine);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ApplyAsync(
            source, reversal, Guid.NewGuid(), PostedAtUtc, CancellationToken.None);
        result.IsSuccess.ShouldBeTrue(result.IsFailure ? result.Error.ToString() : null);
        await context.SaveChangesAsync();

        InventoryAdjustment reversalAdjustment = await context.InventoryAdjustments.SingleAsync(
            item => item.Id == reversal.Id);
        reversalAdjustment.CountId.ShouldBeNull();
        reversalAdjustment.AdjustmentKind.ShouldBe(AdjustmentKind.DirectCorrection);
        reversalAdjustment.Status.ShouldBe(InventoryAdjustmentStatus.Posted);
        reversalAdjustment.Reason.ShouldBe("Wrong variance");
        AdjustmentLine reversalDetail = await context.AdjustmentLines.SingleAsync(
            item => item.AdjustmentId == reversal.Id);
        reversalDetail.Difference.ShouldBe(-2m);
        (await context.InventoryAdjustments.SingleAsync(item => item.Id == source.Id)).Status
            .ShouldBe(InventoryAdjustmentStatus.Reversed);
    }

    [Fact]
    public async Task ValidateAsync_Should_Reject_DisposalSource()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument source, DocumentLine sourceLine, _) =
            CreatePostedAdjustment(context, Guid.NewGuid(), null, difference: -1m, kind: AdjustmentKind.Disposal);
        await context.SaveChangesAsync();
        WarehouseDocument reversal = CreateReversal(context, source, sourceLine);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(source, reversal, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Disposals.ReversalNotAllowed");
        (await context.InventoryAdjustments.AnyAsync(item => item.Id == reversal.Id)).ShouldBeFalse();
    }

    private static AdjustmentReversalSideEffectStrategy CreateStrategy(TestDbContext context) => new(context);

    private static Guid SeedClosedCount(TestDbContext context)
    {
        var countId = Guid.NewGuid();
        InventoryCount count = InventoryCount.Plan(
            countId, Guid.NewGuid(), Guid.NewGuid(), InventoryCountType.Scheduled,
            InventoryCountScopeType.EntireWarehouse, null, FreezePolicy.NoFreeze, PostedAtUtc, "Unplanned audit sweep").Value;
        context.InventoryCounts.Add(count);
        count.Start(PostedAtUtc).IsSuccess.ShouldBeTrue();
        count.Complete(PostedAtUtc, true).IsSuccess.ShouldBeTrue();
        count.Close(PostedAtUtc, true).IsSuccess.ShouldBeTrue();
        return countId;
    }

    private static (WarehouseDocument Source, DocumentLine Line, InventoryAdjustment Adjustment) CreatePostedAdjustment(
        TestDbContext context,
        Guid warehouseId,
        Guid? countId,
        decimal difference,
        AdjustmentKind kind = AdjustmentKind.CountVariance)
    {
        var source = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), warehouseId, DocumentType.Adjustment, $"ADJ-{Guid.NewGuid():N}");
        source.UpdatePaperReference("PAPER-1", 2026).IsSuccess.ShouldBeTrue();
        source.SetSignedCopy(Guid.NewGuid()).IsSuccess.ShouldBeTrue();
        context.WarehouseDocuments.Add(source);
        Result<DocumentLine> line = DocumentLine.Create(
            Guid.NewGuid(), source.Id, Guid.NewGuid(), DocumentLineType.Normal, 2m, Guid.NewGuid(), 2m,
            null, null, null);
        line.IsSuccess.ShouldBeTrue();
        context.DocumentLines.Add(line.Value);
        InventoryAdjustment adjustment = InventoryAdjustment.Create(
            source.Id, countId, kind, "Count variance").Value;
        context.InventoryAdjustments.Add(adjustment);
        context.AdjustmentLines.Add(AdjustmentLine.Create(
            line.Value.Id, source.Id, difference, "Count variance").Value);
        source.Submit().IsSuccess.ShouldBeTrue();
        source.MarkPosted(Guid.NewGuid(), PostedAtUtc).IsSuccess.ShouldBeTrue();
        adjustment.MarkPosted().IsSuccess.ShouldBeTrue();
        return (source, line.Value, adjustment);
    }

    private static WarehouseDocument CreateReversal(
        TestDbContext context, WarehouseDocument source, DocumentLine sourceLine)
    {
        var reversal = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), source.WarehouseId, source.DocumentType, $"REV-{Guid.NewGuid():N}", source.Id);
        reversal.UpdatePaperReference("PAPER-2", 2026).IsSuccess.ShouldBeTrue();
        reversal.SetSignedCopy(Guid.NewGuid()).IsSuccess.ShouldBeTrue();
        reversal.SetPendingLifecycleReason("Wrong variance");
        reversal.Submit().IsSuccess.ShouldBeTrue();
        context.WarehouseDocuments.Add(reversal);
        Result<DocumentLine> line = DocumentLine.Create(
            Guid.NewGuid(), reversal.Id, sourceLine.MaterialId, DocumentLineType.Normal,
            sourceLine.Quantity, sourceLine.UnitId, sourceLine.BaseQuantity,
            null, null, null, sourceLineId: sourceLine.Id);
        line.IsSuccess.ShouldBeTrue();
        context.DocumentLines.Add(line.Value);
        return reversal;
    }
}
