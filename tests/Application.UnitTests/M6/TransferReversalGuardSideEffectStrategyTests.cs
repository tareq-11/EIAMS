using Application.UnitTests.Abstractions;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.Custodies;
using Domain.DocumentLines;
using Domain.WarehouseDocuments;
using Infrastructure.Assets;
using Infrastructure.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;
using Shouldly;

namespace Application.UnitTests.M6;

/// <summary>
/// G-2 focused coverage for reversing a posted Transfer: the moved asset must be relocated back to
/// the source warehouse when it is safe, and reversal must fail closed once the asset has been used
/// downstream (issued, moved on, disposed) or is under an active custody.
/// </summary>
public sealed class TransferReversalGuardSideEffectStrategyTests : BaseHandlerTest
{
    private const string BlockedCode = "WarehouseDocuments.TransferReversalBlockedByDownstream";

    private static readonly DateTime TransferPostedAtUtc = new(2026, 2, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ValidateAsync_Should_Succeed_WhenMovedAssetStillSitsAtTheTransferState()
    {
        await using TestDbContext context = CreateDbContext();
        var sourceWarehouseId = Guid.NewGuid();
        var destinationWarehouseId = Guid.NewGuid();
        (WarehouseDocument source, DocumentLine line) = CreateTransfer(context, sourceWarehouseId, Guid.NewGuid());
        Asset asset = CreateAsset(context, line.MaterialId, destinationWarehouseId);
        AddAssetHistory(context, asset.Id, Guid.NewGuid(), AssetMovementType.Received, TransferPostedAtUtc.AddHours(-5));
        AddAssetHistory(context, asset.Id, source.Id, AssetMovementType.Transferred, TransferPostedAtUtc);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenMovedAssetWasIssuedDownstream()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument source, DocumentLine line) = CreateTransfer(context, Guid.NewGuid(), Guid.NewGuid());
        Asset asset = CreateAsset(context, line.MaterialId, Guid.NewGuid());
        AddAssetHistory(context, asset.Id, Guid.NewGuid(), AssetMovementType.Received, TransferPostedAtUtc.AddHours(-5));
        AddAssetHistory(context, asset.Id, source.Id, AssetMovementType.Transferred, TransferPostedAtUtc);
        AddAssetHistory(context, asset.Id, Guid.NewGuid(), AssetMovementType.Issued, TransferPostedAtUtc.AddHours(1));
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
        ReadIntDetail(result.Error, "downstream_asset_count").ShouldBe(1);
        result.Error.Description.ShouldContain("تسوية");
    }

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenMovedAssetIsUnderActiveCustody()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument source, DocumentLine line) = CreateTransfer(context, Guid.NewGuid(), Guid.NewGuid());
        Asset asset = CreateAsset(context, line.MaterialId, Guid.NewGuid());
        AddAssetHistory(context, asset.Id, source.Id, AssetMovementType.Transferred, TransferPostedAtUtc);
        context.Custodies.Add(Custody.Open(
            Guid.NewGuid(), asset.Id, PartyType.Employee, Guid.NewGuid(), CustodyKind.Personal,
            Guid.NewGuid(), TransferPostedAtUtc.AddHours(1)).Value);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenMovedAssetIsDisposed()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument source, DocumentLine line) = CreateTransfer(context, Guid.NewGuid(), Guid.NewGuid());
        Asset asset = CreateAsset(context, line.MaterialId, Guid.NewGuid());
        AddAssetHistory(context, asset.Id, source.Id, AssetMovementType.Transferred, TransferPostedAtUtc);
        context.AssetCurrentStatuses.Add(new AssetCurrentStatusView
        {
            AssetId = asset.Id,
            MaterialId = asset.MaterialId,
            AssetNumber = asset.AssetNumber,
            CurrentStatus = AssetCurrentStatus.Disposed
        });
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }

    [Fact]
    public async Task ValidateAsync_Should_FailClosed_WhenSourceHasNoPostingTime()
    {
        await using TestDbContext context = CreateDbContext();
        var source = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), Guid.NewGuid(), DocumentType.Transfer, $"TR-{Guid.NewGuid():N}");

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }
    [Fact]
    public async Task ValidateAsync_Should_Succeed_ForConsumableTransferWithNoMovedAssets()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument source = CreatePostedDocument(context, Guid.NewGuid(), DocumentType.Transfer);
        Result<DocumentLine> consumableLine = DocumentLine.Create(
            Guid.NewGuid(), source.Id, Guid.NewGuid(), DocumentLineType.Normal, 5m, Guid.NewGuid(), 5m,
            null, null, null);
        consumableLine.IsSuccess.ShouldBeTrue();
        context.DocumentLines.Add(consumableLine.Value);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task ValidateAsync_Should_Ignore_NonTransferSourceType()
    {
        await using TestDbContext context = CreateDbContext();
        // The guard short-circuits on a non-Transfer source before any posting-time inspection, so a
        // draft Opening document is enough to prove it is left untouched.
        var source = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), Guid.NewGuid(), DocumentType.Opening, $"OP-{Guid.NewGuid():N}");
        context.WarehouseDocuments.Add(source);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task ApplyAsync_Should_ReturnAssetToSourceWarehouse_AndAppendTransferredHistory()
    {
        await using TestDbContext context = CreateDbContext();
        var sourceWarehouseId = Guid.NewGuid();
        var destinationWarehouseId = Guid.NewGuid();
        (WarehouseDocument source, DocumentLine line) = CreateTransfer(context, sourceWarehouseId, Guid.NewGuid());
        Asset asset = CreateAsset(context, line.MaterialId, destinationWarehouseId);
        AddAssetHistory(context, asset.Id, source.Id, AssetMovementType.Transferred, TransferPostedAtUtc);
        await context.SaveChangesAsync();
        WarehouseDocument reversal = CreateReversal(context, source);

        Result result = await CreateStrategy(context).ApplyAsync(
            source, reversal, Guid.NewGuid(), TransferPostedAtUtc.AddHours(2), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        Asset reloaded = await context.Assets.SingleAsync(item => item.Id == asset.Id);
        reloaded.WarehouseId.ShouldBe(sourceWarehouseId);
        AssetMovementHistory latest = await context.AssetMovementHistories
            .Where(item => item.AssetId == asset.Id)
            .OrderByDescending(item => item.MovedAtUtc)
            .ThenByDescending(item => item.Id)
            .FirstAsync();
        latest.MovementType.ShouldBe(AssetMovementType.Transferred);
        latest.DocumentId.ShouldBe(reversal.Id);
    }

    private static TransferReversalGuardSideEffectStrategy CreateStrategy(TestDbContext context) =>
        new(context, new AssetUsageChecker(context));

    private static (WarehouseDocument Source, DocumentLine Line) CreateTransfer(
        TestDbContext context,
        Guid sourceWarehouseId,
        Guid materialId)
    {
        WarehouseDocument source = CreatePostedDocument(context, sourceWarehouseId, DocumentType.Transfer);
        Result<DocumentLine> line = DocumentLine.Create(
            Guid.NewGuid(), source.Id, materialId, DocumentLineType.Asset, 1m, Guid.NewGuid(), 1m,
            null, null, null);
        line.IsSuccess.ShouldBeTrue();
        context.DocumentLines.Add(line.Value);
        return (source, line.Value);
    }

    private static WarehouseDocument CreatePostedDocument(
        TestDbContext context,
        Guid warehouseId,
        DocumentType documentType)
    {
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), warehouseId, documentType, $"TR-{Guid.NewGuid():N}");
        document.UpdatePaperReference("PAPER-1", 2026).IsSuccess.ShouldBeTrue();
        document.SetSignedCopy(Guid.NewGuid()).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        document.MarkPosted(Guid.NewGuid(), TransferPostedAtUtc).IsSuccess.ShouldBeTrue();
        context.WarehouseDocuments.Add(document);
        context.SaveChanges();
        return document;
    }

    private static WarehouseDocument CreateReversal(TestDbContext context, WarehouseDocument source)
    {
        var reversal = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), source.WarehouseId, source.DocumentType, $"REV-{Guid.NewGuid():N}", source.Id);
        context.WarehouseDocuments.Add(reversal);
        context.SaveChanges();
        return reversal;
    }

    private static Asset CreateAsset(TestDbContext context, Guid materialId, Guid warehouseId)
    {
        Asset asset = Asset.CreateReceived(
            Guid.NewGuid(), materialId, warehouseId, Guid.NewGuid(),
            $"AST-{Guid.NewGuid():N}"[..16], new DateOnly(2026, 1, 1)).Value;
        context.Assets.Add(asset);
        return asset;
    }

    private static void AddAssetHistory(
        TestDbContext context,
        Guid assetId,
        Guid documentId,
        AssetMovementType movementType,
        DateTime movedAtUtc) =>
        context.AssetMovementHistories.Add(
            AssetMovementHistory.Create(Guid.NewGuid(), assetId, documentId, movementType, movedAtUtc).Value);

    private static int ReadIntDetail(Error error, string propertyName) =>
        (int)error.Details!.GetType().GetProperty(propertyName)!.GetValue(error.Details)!;
}
