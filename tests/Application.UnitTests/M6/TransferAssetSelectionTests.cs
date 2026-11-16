using Application.Abstractions.Assets;
using Application.Abstractions.Data;
using Application.Abstractions.Policies;
using Application.TransferInfos;
using Application.UnitTests.Abstractions;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLineAssetSelections;
using Domain.DocumentLines;
using Domain.TransferInfos;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Assets;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SharedKernel;
using Shouldly;

namespace Application.UnitTests.M6;

/// <summary>
/// Coverage for the Transfer asset-selection path of the posting strategy: a Transfer may only move
/// an asset that is InStock in the source warehouse, judged by the DERIVED status read from the
/// <c>v_asset_current_status</c> view.
/// <para>
/// R11 (decision D-RAE-01) defers individual asset transfer to v2, so the selection itself is refused
/// upstream (see <see cref="TransferAssetLineRefusalTests"/>). The posting-service assertions below
/// therefore describe the path v2 will use; they are kept until the v2 cleanup removes it.
/// </para>
/// </summary>
public sealed class TransferAssetSelectionTests : BaseHandlerTest
{
    [Fact]
    public async Task TransferSelection_Should_Succeed_WhenAssetIsInStockAtSource()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = CreateTransferDocument(context, lineQuantity: 1m);
        Asset asset = CreateAsset(line.MaterialId, document.WarehouseId);
        context.Add(asset);
        context.AssetCurrentStatuses.Add(CreateStatus(asset, AssetCurrentStatus.InStock));
        context.DocumentLineAssetSelections.Add(
            DocumentLineAssetSelection.Create(Guid.NewGuid(), document.Id, line.Id, asset.Id).Value);
        await context.SaveChangesAsync();

        Result<IReadOnlyList<Asset>> result = await CreateService(context)
            .LockAndValidateForTransferAsync(document, [line], CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Single().Id.ShouldBe(asset.Id);
    }

    [Fact]
    public async Task TransferSelection_Should_Reject_WhenAssetIsInAnotherWarehouse()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = CreateTransferDocument(context, lineQuantity: 1m);
        Asset asset = CreateAsset(line.MaterialId, Guid.NewGuid());
        context.Add(asset);
        context.AssetCurrentStatuses.Add(CreateStatus(asset, AssetCurrentStatus.InStock));
        context.DocumentLineAssetSelections.Add(
            DocumentLineAssetSelection.Create(Guid.NewGuid(), document.Id, line.Id, asset.Id).Value);
        await context.SaveChangesAsync();

        Result<IReadOnlyList<Asset>> result = await CreateService(context)
            .LockAndValidateForTransferAsync(document, [line], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("DocumentLineAssetSelections.AssetNotInSourceWarehouse");
    }

    [Theory]
    [InlineData(AssetCurrentStatus.Disposed)]
    [InlineData(AssetCurrentStatus.InCustody)]
    [InlineData(AssetCurrentStatus.Issued)]
    [InlineData(AssetCurrentStatus.Unknown)]
    public async Task TransferSelection_Should_Reject_WhenDerivedStatusIsNotInStock(AssetCurrentStatus status)
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = CreateTransferDocument(context, lineQuantity: 1m);
        Asset asset = CreateAsset(line.MaterialId, document.WarehouseId);
        context.Add(asset);
        context.AssetCurrentStatuses.Add(CreateStatus(asset, status));
        context.DocumentLineAssetSelections.Add(
            DocumentLineAssetSelection.Create(Guid.NewGuid(), document.Id, line.Id, asset.Id).Value);
        await context.SaveChangesAsync();

        Result<IReadOnlyList<Asset>> result = await CreateService(context)
            .LockAndValidateForTransferAsync(document, [line], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("DocumentLineAssetSelections.AssetNotInStock");
    }

    [Fact]
    public async Task TransferSelection_Should_Reject_WhenSelectionCountDoesNotMatchQuantity()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = CreateTransferDocument(context, lineQuantity: 2m);
        Asset asset = CreateAsset(line.MaterialId, document.WarehouseId);
        context.Add(asset);
        context.AssetCurrentStatuses.Add(CreateStatus(asset, AssetCurrentStatus.InStock));
        context.DocumentLineAssetSelections.Add(
            DocumentLineAssetSelection.Create(Guid.NewGuid(), document.Id, line.Id, asset.Id).Value);
        await context.SaveChangesAsync();

        Result<IReadOnlyList<Asset>> result = await CreateService(context)
            .LockAndValidateForTransferAsync(document, [line], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("DocumentLineAssetSelections.CountMismatch");
    }

    [Fact]
    public async Task Submit_Should_Pass_ForConsumableTransferWithoutSelections()
    {
        // Regression guard: a consumable Transfer carries no asset lines and must stay unaffected.
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = CreateTransferDocument(
            context, lineQuantity: 3m, lineType: DocumentLineType.Normal);
        await context.SaveChangesAsync();

        Result result = await CreateSubmitValidator(context)
            .ValidateAsync(document, [line], CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    private static (WarehouseDocument Document, DocumentLine Line) CreateTransferDocument(
        TestDbContext context,
        decimal lineQuantity,
        DocumentLineType lineType = DocumentLineType.Asset)
    {
        var sourceWarehouseId = Guid.NewGuid();
        var destinationWarehouseId = Guid.NewGuid();
        context.Warehouses.AddRange(
            Warehouse.Create(sourceWarehouseId, Guid.NewGuid(), "Source", $"WS-{Guid.NewGuid():N}"[..8], "Main", true),
            Warehouse.Create(destinationWarehouseId, Guid.NewGuid(), "Destination", $"WD-{Guid.NewGuid():N}"[..8], "Main", true));

        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), sourceWarehouseId, DocumentType.Transfer, $"TR-{Guid.NewGuid():N}");
        var materialId = Guid.NewGuid();
        DocumentLine line = DocumentLine.Create(
            Guid.NewGuid(), document.Id, materialId, lineType, lineQuantity, Guid.NewGuid(), lineQuantity,
            null, null, null).Value;
        Result<TransferInfo> transferInfo = TransferInfo.Create(document.Id, destinationWarehouseId, "Replenishment");
        transferInfo.IsSuccess.ShouldBeTrue();

        context.AddRange(document, line, transferInfo.Value);
        return (document, line);
    }

    private static Asset CreateAsset(Guid materialId, Guid warehouseId) =>
        Asset.CreateReceived(
            Guid.NewGuid(), materialId, warehouseId, Guid.NewGuid(),
            $"AST-{Guid.NewGuid():N}"[..16], new DateOnly(2026, 1, 1)).Value;

    private static AssetCurrentStatusView CreateStatus(Asset asset, AssetCurrentStatus status) => new()
    {
        AssetId = asset.Id,
        MaterialId = asset.MaterialId,
        WarehouseId = asset.WarehouseId,
        AssetNumber = asset.AssetNumber,
        SerialNumber = asset.SerialNumber,
        CurrentStatus = status
    };

    private static AssetPostingSelectionService CreateService(TestDbContext context)
    {
        IAssetKeyLock assetKeyLock = Substitute.For<IAssetKeyLock>();
        assetKeyLock.AcquireAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        return new AssetPostingSelectionService(context, assetKeyLock);
    }

    private static TransferSubmissionValidator CreateSubmitValidator(TestDbContext context)
    {
        ITransferPolicyService transferPolicyService = Substitute.For<ITransferPolicyService>();
        transferPolicyService.EnsureTransferAllowedAsync(
                Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        return new TransferSubmissionValidator(
            context,
            transferPolicyService,
            Microsoft.Extensions.Options.Options.Create(new Application.Warehouses.WarehouseCapabilityMigrationOptions()));
    }
}
