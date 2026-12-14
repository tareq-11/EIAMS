using Application.UnitTests.Abstractions;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.Custodies;
using Domain.DocumentLineAssetSelections;
using Domain.DocumentLines;
using Domain.InventoryCounts;
using Domain.StockMovements;
using Domain.WarehouseDocuments;
using Infrastructure.Assets;
using Infrastructure.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;
using Shouldly;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// Focused coverage for the G-1 reversal guard (decision G-1, PRD §6.12): a posted Receiving whose
/// goods were issued, transferred out, or adjusted downstream cannot be reversed, and the check
/// must not depend on the receipt having created assets.
/// </summary>
public sealed class ReceivingReversalGuardSideEffectStrategyTests : BaseHandlerTest
{
    private const string BlockedCode = "WarehouseDocuments.ReceivingReversalBlockedByDownstream";

    private static readonly DateTime ReceiptPostedAtUtc = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenMaterialWasIssuedAfterTheReceipt()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, _) = CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);
        AddOutboundMovement(context, warehouseId, materialId, MovementType.Issue, -4m, ReceiptPostedAtUtc.AddHours(1));

        Result result = await CreateStrategy(context).ValidateAsync(
            source,
            CreateReversal(context, source),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
        ReadIntDetail(result.Error, "downstream_movement_count").ShouldBe(1);
        result.Error.Description.ShouldContain("تسوية");
    }

    [Fact]
    public async Task ValidateAsync_Should_Succeed_WhenNoDownstreamMovementExists()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        (WarehouseDocument source, _) = CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, Guid.NewGuid());

        Result result = await CreateStrategy(context).ValidateAsync(
            source,
            CreateReversal(context, source),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task ValidateAsync_Should_FailClosed_WhenSourceHasNoPostingTime()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        // A draft Receiving has never been posted, so there is no reliable boundary: fail closed.
        (WarehouseDocument source, _) = CreateReceiving(context, warehouseId, postedAtUtc: null, Guid.NewGuid());

        Result result = await CreateStrategy(context).ValidateAsync(
            source,
            CreateReversal(context, source),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }

    [Fact]
    public async Task ValidateAsync_Should_FailClosed_WhenSourceHasNoLines()
    {
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument source = CreatePostedDocument(context, Guid.NewGuid(), DocumentType.Receiving);

        Result result = await CreateStrategy(context).ValidateAsync(
            source,
            CreateReversal(context, source),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }

    [Theory]
    [InlineData(MovementType.Issue)]
    [InlineData(MovementType.TransferOut)]
    [InlineData(MovementType.AdjustmentOut)]
    public async Task ValidateAsync_Should_Block_ForEveryOutboundMovementType(MovementType movementType)
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, _) = CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);
        AddOutboundMovement(context, warehouseId, materialId, movementType, -1m, ReceiptPostedAtUtc.AddMinutes(30));

        Result result = await CreateStrategy(context).ValidateAsync(
            source,
            CreateReversal(context, source),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }

    [Fact]
    public async Task ValidateAsync_Should_Ignore_MovementPostedBeforeTheReceipt()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, _) = CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);
        // The same material was consumed before this receipt existed: it does not depend on it.
        AddOutboundMovement(context, warehouseId, materialId, MovementType.Issue, -2m, ReceiptPostedAtUtc.AddHours(-1));

        Result result = await CreateStrategy(context).ValidateAsync(
            source,
            CreateReversal(context, source),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task ValidateAsync_Should_Ignore_InboundMovementAndOtherWarehouse()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, _) = CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);
        // A positive (inbound) movement is not consumption.
        AddOutboundMovement(context, warehouseId, materialId, MovementType.Receipt, 3m, ReceiptPostedAtUtc.AddHours(1));
        // An outbound movement from a different warehouse is out of scope.
        AddOutboundMovement(context, Guid.NewGuid(), materialId, MovementType.Issue, -3m, ReceiptPostedAtUtc.AddHours(1));

        Result result = await CreateStrategy(context).ValidateAsync(
            source,
            CreateReversal(context, source),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenRegisteredAssetHasDownstreamUsage()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, IReadOnlyList<Guid> lineIds) =
            CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);

        Asset asset = Asset.CreateReceived(
            Guid.NewGuid(),
            materialId,
            warehouseId,
            lineIds[0],
            "AST-G1-1",
            new DateOnly(2026, 1, 1)).Value;
        context.Assets.Add(asset);
        await context.SaveChangesAsync();

        AddOutboundMovement(context, warehouseId, materialId, MovementType.Issue, -1m, ReceiptPostedAtUtc.AddHours(3));

        Result result = await CreateStrategy(context).ValidateAsync(
            source,
            CreateReversal(context, source),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
        ReadIntDetail(result.Error, "downstream_asset_count").ShouldBe(1);
    }

    [Fact]
    public async Task ApplyAsync_Should_CancelAndRetainSourceAssetsWithReversalMovement_WhenSafe()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, IReadOnlyList<Guid> lineIds) =
            CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);

        Asset asset = Asset.CreateReceived(
            Guid.NewGuid(),
            materialId,
            warehouseId,
            lineIds[0],
            "AST-G1-2",
            new DateOnly(2026, 1, 1)).Value;
        context.Assets.Add(asset);
        await context.SaveChangesAsync();

        WarehouseDocument reversal = CreateReversal(context, source);
        Result result = await CreateStrategy(context).ApplyAsync(
            source,
            reversal,
            Guid.NewGuid(),
            ReceiptPostedAtUtc.AddHours(1),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await context.SaveChangesAsync();
        Asset retained = await context.Assets.SingleAsync(item => item.ReceiptLineId == lineIds[0]);
        retained.IsCancelled.ShouldBeTrue();
        AssetMovementHistory cancellation = await context.AssetMovementHistories
            .SingleAsync(item => item.AssetId == retained.Id);
        cancellation.DocumentId.ShouldBe(source.Id);
        cancellation.MovementType.ShouldBe(AssetMovementType.RegistrationReversed);
    }

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenRegisteredAssetHasCustodyReference()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, IReadOnlyList<Guid> lineIds) =
            CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);
        Asset asset = CreateAsset(context, materialId, warehouseId, lineIds[0]);

        Custody custody = Custody.Open(
            Guid.NewGuid(), asset.Id, PartyType.Employee, Guid.NewGuid(),
            CustodyKind.Personal, source.Id, ReceiptPostedAtUtc.AddHours(1)).Value;
        context.Custodies.Add(custody);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
        ReadIntDetail(result.Error, "downstream_asset_count").ShouldBe(1);
    }

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenRegisteredAssetHasClosedCustodyReference()
    {
        // Any custody row blocks, not only Active: the Restrict FK has no status filter,
        // a Closed custody is historical (and reopenable), and would still violate the FK.
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, IReadOnlyList<Guid> lineIds) =
            CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);
        Asset asset = CreateAsset(context, materialId, warehouseId, lineIds[0]);

        Custody custody = Custody.Open(
            Guid.NewGuid(), asset.Id, PartyType.Employee, Guid.NewGuid(),
            CustodyKind.Personal, source.Id, ReceiptPostedAtUtc.AddHours(1)).Value;
        custody.Close(Guid.NewGuid(), ReceiptPostedAtUtc.AddDays(1)).IsSuccess.ShouldBeTrue();
        custody.Status.ShouldBe(CustodyStatus.Closed);
        context.Custodies.Add(custody);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }

    [Fact]
    public async Task ApplyAsync_Should_RefuseAndKeepAsset_WhenAssetHasCustodyReference()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, IReadOnlyList<Guid> lineIds) =
            CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);
        Asset asset = CreateAsset(context, materialId, warehouseId, lineIds[0]);

        Custody custody = Custody.Open(
            Guid.NewGuid(), asset.Id, PartyType.Employee, Guid.NewGuid(),
            CustodyKind.Personal, source.Id, ReceiptPostedAtUtc.AddHours(1)).Value;
        context.Custodies.Add(custody);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ApplyAsync(
            source, CreateReversal(context, source), Guid.NewGuid(),
            ReceiptPostedAtUtc.AddHours(1), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
        await context.SaveChangesAsync();
        (await context.Assets.AnyAsync(item => item.Id == asset.Id)).ShouldBeTrue();
        (await context.Custodies.AnyAsync(item => item.Id == custody.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenAssetHasDocumentLineSelectionReference()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, IReadOnlyList<Guid> lineIds) =
            CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);
        Asset asset = CreateAsset(context, materialId, warehouseId, lineIds[0]);

        DocumentLineAssetSelection selection = DocumentLineAssetSelection.Create(
            Guid.NewGuid(), Guid.NewGuid(), lineIds[0], asset.Id).Value;
        context.DocumentLineAssetSelections.Add(selection);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }

    [Fact]
    public async Task ValidateAsync_Should_Block_WhenAssetHasInventoryCountLineReference()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        (WarehouseDocument source, IReadOnlyList<Guid> lineIds) =
            CreateReceiving(context, warehouseId, ReceiptPostedAtUtc, materialId);
        Asset asset = CreateAsset(context, materialId, warehouseId, lineIds[0]);

        InventoryCountLine countLine = InventoryCountLine.Create(
            Guid.NewGuid(), Guid.NewGuid(), materialId, asset.Id, 1m).Value;
        context.InventoryCountLines.Add(countLine);
        await context.SaveChangesAsync();

        Result result = await CreateStrategy(context).ValidateAsync(
            source, CreateReversal(context, source), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(BlockedCode);
    }

    private static Asset CreateAsset(
        TestDbContext context, Guid materialId, Guid warehouseId, Guid lineId)
    {
        Asset asset = Asset.CreateReceived(
            Guid.NewGuid(), materialId, warehouseId, lineId,
            $"AST-{Guid.NewGuid():N}", new DateOnly(2026, 1, 1)).Value;
        context.Assets.Add(asset);
        context.SaveChanges();
        return asset;
    }

    private static ReceivingReversalGuardSideEffectStrategy CreateStrategy(TestDbContext context) =>
        new(context, new AssetUsageChecker(context));

    private static (WarehouseDocument Source, IReadOnlyList<Guid> LineIds) CreateReceiving(
        TestDbContext context,
        Guid warehouseId,
        DateTime? postedAtUtc,
        params Guid[] materialIds)
    {
        WarehouseDocument source = postedAtUtc is null
            ? WarehouseDocument.CreateDraft(Guid.NewGuid(), warehouseId, DocumentType.Receiving, $"RCV-{Guid.NewGuid():N}")
            : CreatePostedDocument(context, warehouseId, DocumentType.Receiving);

        var lineIds = new List<Guid>();

        foreach (Guid materialId in materialIds)
        {
            var lineId = Guid.NewGuid();
            Result<DocumentLine> line = DocumentLine.Create(
                lineId,
                source.Id,
                materialId,
                DocumentLineType.Normal,
                10m,
                Guid.NewGuid(),
                10m,
                null,
                null,
                null);
            line.IsSuccess.ShouldBeTrue();
            lineIds.Add(lineId);
            context.DocumentLines.Add(line.Value);
        }

        if (postedAtUtc is null)
        {
            context.WarehouseDocuments.Add(source);
        }

        context.SaveChanges();

        return (source, lineIds);
    }

    private static WarehouseDocument CreatePostedDocument(
        TestDbContext context,
        Guid warehouseId,
        DocumentType documentType)
    {
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            warehouseId,
            documentType,
            $"RCV-{Guid.NewGuid():N}");
        document.UpdatePaperReference("PAPER-1", 2026).IsSuccess.ShouldBeTrue();
        document.SetSignedCopy(Guid.NewGuid()).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        document.MarkPosted(Guid.NewGuid(), ReceiptPostedAtUtc).IsSuccess.ShouldBeTrue();
        context.WarehouseDocuments.Add(document);
        context.SaveChanges();
        return document;
    }

    private static WarehouseDocument CreateReversal(TestDbContext context, WarehouseDocument source)
    {
        var reversal = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            source.WarehouseId,
            source.DocumentType,
            $"REV-{Guid.NewGuid():N}",
            source.Id);
        context.WarehouseDocuments.Add(reversal);
        context.SaveChanges();
        return reversal;
    }

    private static void AddOutboundMovement(
        TestDbContext context,
        Guid warehouseId,
        Guid materialId,
        MovementType movementType,
        decimal quantityDelta,
        DateTime postedAtUtc)
    {
        Result<StockMovement> movement = StockMovement.Create(
            Guid.NewGuid(),
            warehouseId,
            materialId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            movementType,
            quantityDelta,
            Guid.NewGuid(),
            postedAtUtc);
        movement.IsSuccess.ShouldBeTrue();
        context.StockMovements.Add(movement.Value);
        context.SaveChanges();
    }

    private static int ReadIntDetail(Error error, string propertyName) =>
        (int)error.Details!.GetType().GetProperty(propertyName)!.GetValue(error.Details)!;
}
