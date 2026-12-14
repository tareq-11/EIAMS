using Application.UnitTests.Abstractions;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.Custodies;
using Domain.DocumentLineAssetSelections;
using Domain.DocumentLines;
using Domain.InventoryCounts;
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
        (await context.Assets.SingleAsync(item => item.Id == asset.Id)).IsCancelled.ShouldBeTrue();
        (await context.Assets.AnyAsync(item => item.Id == unrelated.Id)).ShouldBeTrue();
        AssetMovementHistory reversalMovement = await context.AssetMovementHistories
            .SingleAsync(item => item.AssetId == asset.Id);
        reversalMovement.DocumentId.ShouldBe(source.Id);
        reversalMovement.MovementType.ShouldBe(AssetMovementType.RegistrationReversed);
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

    private const string BlockedCode = "OpeningDocuments.ReversalBlockedByDownstream";

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenOpeningAssetHasClosedCustodyReference()
    {
        // Any custody row blocks, not only Active: the Restrict FK has no status filter,
        // a Closed custody is historical (and reopenable), and would still violate the FK.
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument source, Guid lineId, Guid materialId) = CreatePostedOpeningWithAssetLine(context);
        Asset asset = CreateOpeningAsset(context, source, lineId, materialId);

        Custody custody = Custody.Open(
            Guid.NewGuid(), asset.Id, PartyType.Employee, Guid.NewGuid(),
            CustodyKind.Personal, source.Id, PostedAtUtc.AddHours(1)).Value;
        custody.Close(Guid.NewGuid(), PostedAtUtc.AddDays(1)).IsSuccess.ShouldBeTrue();
        context.Custodies.Add(custody);
        await context.SaveChangesAsync();

        var reversal = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), source.WarehouseId, DocumentType.Opening,
            $"REV-{Guid.NewGuid():N}", source.Id);

        Result result = await new OpeningReversalGuardSideEffectStrategy(context)
            .ValidateAsync(source, reversal, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }

    [Fact]
    public async Task ApplyAsync_Should_RefuseAndKeepAssetAndInitializationState_WhenAssetHasCustodyReference()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument source, Guid lineId, Guid materialId) = CreatePostedOpeningWithAssetLine(context);
        Asset asset = CreateOpeningAsset(context, source, lineId, materialId);

        var state = WarehouseInitializationState.RecordInitial(
            source.WarehouseId, source.Id, new DateOnly(2026, 1, 1),
            isZeroStock: false, PostedAtUtc, Guid.NewGuid());
        context.WarehouseInitializationStates.Add(state);

        Custody custody = Custody.Open(
            Guid.NewGuid(), asset.Id, PartyType.Employee, Guid.NewGuid(),
            CustodyKind.Personal, source.Id, PostedAtUtc.AddHours(1)).Value;
        context.Custodies.Add(custody);
        await context.SaveChangesAsync();

        var reversal = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), source.WarehouseId, DocumentType.Opening,
            $"REV-{Guid.NewGuid():N}", source.Id);

        Result result = await new OpeningReversalGuardSideEffectStrategy(context).ApplyAsync(
            source, reversal, Guid.NewGuid(), PostedAtUtc.AddHours(1), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
        await context.SaveChangesAsync();
        (await context.Assets.AnyAsync(item => item.Id == asset.Id)).ShouldBeTrue();
        WarehouseInitializationState persisted = await context.WarehouseInitializationStates
            .AsNoTracking()
            .SingleAsync(item => item.WarehouseId == source.WarehouseId);
        persisted.Status.ShouldBe(InitializationStatus.Initialized);
    }

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenOpeningAssetHasInventoryCountLineReference()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument source, Guid lineId, Guid materialId) = CreatePostedOpeningWithAssetLine(context);
        Asset asset = CreateOpeningAsset(context, source, lineId, materialId);

        InventoryCountLine countLine = InventoryCountLine.Create(
            Guid.NewGuid(), Guid.NewGuid(), materialId, asset.Id, 1m).Value;
        context.InventoryCountLines.Add(countLine);
        await context.SaveChangesAsync();

        var reversal = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), source.WarehouseId, DocumentType.Opening,
            $"REV-{Guid.NewGuid():N}", source.Id);

        Result result = await new OpeningReversalGuardSideEffectStrategy(context)
            .ValidateAsync(source, reversal, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenOpeningAssetHasDocumentLineSelectionReference()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument source, Guid lineId, Guid materialId) = CreatePostedOpeningWithAssetLine(context);
        Asset asset = CreateOpeningAsset(context, source, lineId, materialId);

        DocumentLineAssetSelection selection = DocumentLineAssetSelection.Create(
            Guid.NewGuid(), Guid.NewGuid(), lineId, asset.Id).Value;
        context.DocumentLineAssetSelections.Add(selection);
        await context.SaveChangesAsync();

        var reversal = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), source.WarehouseId, DocumentType.Opening,
            $"REV-{Guid.NewGuid():N}", source.Id);

        Result result = await new OpeningReversalGuardSideEffectStrategy(context)
            .ValidateAsync(source, reversal, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
        // Validate is read-only: the persisted asset and its dependent selection survive.
        (await context.Assets.AsNoTracking().AnyAsync(item => item.Id == asset.Id)).ShouldBeTrue();
        (await context.DocumentLineAssetSelections.AsNoTracking()
            .AnyAsync(item => item.Id == selection.Id)).ShouldBeTrue();
    }

    private static Asset CreateOpeningAsset(
        TestDbContext context, WarehouseDocument source, Guid lineId, Guid materialId)
    {
        Asset asset = Asset.CreateReceived(
            Guid.NewGuid(), materialId, source.WarehouseId, lineId,
            $"AST-{Guid.NewGuid():N}", new DateOnly(2026, 1, 1)).Value;
        context.Assets.Add(asset);
        context.SaveChanges();
        return asset;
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
