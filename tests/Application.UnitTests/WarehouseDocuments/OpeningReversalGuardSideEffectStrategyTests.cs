using Application.UnitTests.Abstractions;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLines;
using Domain.WarehouseDocuments;
using Infrastructure.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SharedKernel;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// The Opening side-effect strategy is the single owner of <see cref="DocumentType.Opening"/>, so it
/// carries both jobs the type needs: the downstream guard and the asset cleanup a reversal of an
/// Opening requires. This pins the cleanup, which previously lived in a second strategy that could
/// no longer coexist with the guard - the resolver allows exactly one owner per document type.
/// </summary>
public sealed class OpeningReversalGuardSideEffectStrategyTests : BaseHandlerTest
{
    private static readonly DateTime PostedAtUtc = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ApplyAsync_Should_RemoveTheAssetsTheOpeningRegistered()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument source, Guid lineId, Guid materialId) = CreatePostedOpeningWithAssetLine(context);

        Asset asset = Asset.CreateReceived(
            Guid.NewGuid(),
            materialId,
            source.WarehouseId,
            lineId,
            "AST-OPEN-1",
            new DateOnly(2026, 1, 1)).Value;
        Asset unrelated = Asset.CreateReceived(
            Guid.NewGuid(),
            materialId,
            source.WarehouseId,
            Guid.NewGuid(),
            "AST-OPEN-2",
            new DateOnly(2026, 1, 1)).Value;
        context.Assets.AddRange(asset, unrelated);
        await context.SaveChangesAsync();

        var reversal = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            source.WarehouseId,
            DocumentType.Opening,
            $"REV-{Guid.NewGuid():N}",
            source.Id);

        Result result = await new OpeningReversalGuardSideEffectStrategy(context).ApplyAsync(
            source,
            reversal,
            Guid.NewGuid(),
            PostedAtUtc.AddHours(1),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        (await context.Assets.AnyAsync(item => item.Id == asset.Id)).ShouldBeFalse();
        (await context.Assets.AnyAsync(item => item.Id == unrelated.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task ApplyAsync_Should_MarkWarehouseInitializationStateReversed()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument source, _, _) = CreatePostedOpeningWithAssetLine(context);

        var postedBy = Guid.NewGuid();
        DateTime reversedAtUtc = PostedAtUtc.AddHours(2);
        var state = WarehouseInitializationState.RecordInitial(
            source.WarehouseId,
            source.Id,
            new DateOnly(2026, 1, 1),
            isZeroStock: false,
            PostedAtUtc,
            postedBy);
        context.WarehouseInitializationStates.Add(state);
        await context.SaveChangesAsync();

        var reversal = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            source.WarehouseId,
            DocumentType.Opening,
            $"REV-{Guid.NewGuid():N}",
            source.Id);

        Result result = await new OpeningReversalGuardSideEffectStrategy(context).ApplyAsync(
            source,
            reversal,
            postedBy,
            reversedAtUtc,
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        WarehouseInitializationState persisted = await context.WarehouseInitializationStates
            .AsNoTracking()
            .SingleAsync(item => item.WarehouseId == source.WarehouseId);
        persisted.Status.ShouldBe(InitializationStatus.Reversed);
        persisted.ReversedAtUtc.ShouldBe(reversedAtUtc);
        persisted.ReversedBy.ShouldBe(postedBy);
    }

    private static (WarehouseDocument Source, Guid LineId, Guid MaterialId) CreatePostedOpeningWithAssetLine(
        TestDbContext context)
    {
        var materialId = Guid.NewGuid();
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DocumentType.Opening,
            $"OPN-{Guid.NewGuid():N}");
        document.UpdatePaperReference("PAPER-1", 2026).IsSuccess.ShouldBeTrue();
        document.SetOpeningAsOfDate(new DateOnly(2026, 1, 1)).IsSuccess.ShouldBeTrue();
        document.SetSignedCopy(Guid.NewGuid()).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        document.MarkPosted(Guid.NewGuid(), PostedAtUtc).IsSuccess.ShouldBeTrue();
        context.WarehouseDocuments.Add(document);

        var lineId = Guid.NewGuid();
        Result<DocumentLine> line = DocumentLine.Create(
            lineId,
            document.Id,
            materialId,
            DocumentLineType.Asset,
            1m,
            Guid.NewGuid(),
            1m,
            null,
            null,
            null);
        line.IsSuccess.ShouldBeTrue();
        context.DocumentLines.Add(line.Value);
        context.SaveChanges();

        return (document, lineId, materialId);
    }
}
