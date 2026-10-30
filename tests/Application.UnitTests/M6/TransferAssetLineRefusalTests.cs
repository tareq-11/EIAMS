using Application.Abstractions.Assets;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Policies;
using Application.DocumentLineAssetSelections.Add;
using Application.DocumentLines;
using Application.TransferInfos;
using Application.UnitTests.Abstractions;
using Domain.AssetMovementHistories;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLines;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.TransferInfos;
using Domain.UnitsOfMeasure;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.UnitTests.M6;

/// <summary>
/// R11 (decision D-RAE-01): individual asset transfer between warehouses is deferred to v2, so a
/// Transfer document must not carry an Asset line. Both gates - the asset-selection add and the
/// submission/posting validation - must refuse it with the SAME error code, before any asset row
/// is relocated and before any "Transferred" movement can be written.
/// </summary>
public sealed class TransferAssetLineRefusalTests : BaseHandlerTest
{
    [Fact]
    public async Task AddSelection_Should_RefuseAssetSelectionOnATransfer()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = await SeedTransferAsync(context);
        Asset asset = SeedAsset(context, line.MaterialId, document.WarehouseId);
        await context.SaveChangesAsync();

        Result<Guid> result = await CreateAddHandler(context).Handle(
            new AddDocumentLineAssetSelectionCommand(document.Id, line.Id, asset.Id, document.RowVersion),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TransferInfos.AssetLineNotSupported");
        result.Error.Type.ShouldBe(ErrorType.Problem);
        (await context.DocumentLineAssetSelections.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task AddSelection_Should_NotRelocateTheAssetOrWriteATransferredMovement()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = await SeedTransferAsync(context);
        Asset asset = SeedAsset(context, line.MaterialId, document.WarehouseId);
        await context.SaveChangesAsync();

        Result<Guid> result = await CreateAddHandler(context).Handle(
            new AddDocumentLineAssetSelectionCommand(document.Id, line.Id, asset.Id, document.RowVersion),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        Asset reloaded = await context.Assets.SingleAsync(item => item.Id == asset.Id);
        reloaded.WarehouseId.ShouldBe(document.WarehouseId);
        (await context.AssetMovementHistories.CountAsync(
            item => item.MovementType == AssetMovementType.Transferred)).ShouldBe(0);
    }

    [Fact]
    public async Task Submit_Should_RefuseATransferCarryingAnAssetLine()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = await SeedTransferAsync(context);
        SeedAsset(context, line.MaterialId, document.WarehouseId);
        await context.SaveChangesAsync();

        Result result = await CreateSubmitValidator(context).ValidateAsync(document, [line], CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TransferInfos.AssetLineNotSupported");
        result.Error.Type.ShouldBe(ErrorType.Problem);
    }

    [Fact]
    public async Task PostingGate_Should_RefuseATransferCarryingAnAssetLine()
    {
        // The posting coordinator runs the very same submission validation before the posting
        // strategy, so a Transfer with an asset line can never reach the asset relocation.
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, DocumentLine line) = await SeedTransferAsync(context);
        SeedAsset(context, line.MaterialId, document.WarehouseId);
        await context.SaveChangesAsync();

        Result result = await DocumentLineSubmissionValidator.ValidateAsync(
            context,
            document,
            [line],
            new AssetCreationOptions(),
            [CreateSubmitValidator(context)],
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TransferInfos.AssetLineNotSupported");
    }

    private static async Task<(WarehouseDocument Document, DocumentLine Line)> SeedTransferAsync(TestDbContext context)
    {
        var sourceWarehouseId = Guid.NewGuid();
        var destinationWarehouseId = Guid.NewGuid();
        context.Warehouses.AddRange(
            Warehouse.Create(sourceWarehouseId, Guid.NewGuid(), "Source", $"WS-{Guid.NewGuid():N}"[..8], "Main", true),
            Warehouse.Create(destinationWarehouseId, Guid.NewGuid(), "Destination", $"WD-{Guid.NewGuid():N}"[..8], "Main", true));

        var unitId = Guid.NewGuid();
        var domainId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(unitId, "Piece", "PC", "Count"));
        context.MaterialDomains.Add(MaterialDomain.Create(domainId, "Domain", "DM"));
        context.MaterialCategories.Add(MaterialCategory.Create(categoryId, domainId, null, "Category", "CT"));
        context.MaterialFamilies.Add(MaterialFamily.Create(familyId, categoryId, "Family", "FM"));
        var material = Material.Create(
            materialId, familyId, unitId, "Asset", null, $"M-{Guid.NewGuid():N}"[..8],
            MaterialKind.Asset, TrackingType.Serial, false, null);
        context.Materials.Add(material);

        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), sourceWarehouseId, DocumentType.Transfer, $"TR-{Guid.NewGuid():N}");
        Result<DocumentLineProvenance> provenance = DocumentLineProvenance.Create(
            material.CatalogVersion, material.MaterialKind, material.TrackingType, unitId);
        provenance.IsSuccess.ShouldBeTrue();
        DocumentLine line = DocumentLine.Create(
            Guid.NewGuid(), document.Id, materialId, DocumentLineType.Asset, 1m, unitId, 1m,
            null, null, null, provenance: provenance.Value).Value;
        Result<TransferInfo> transferInfo = TransferInfo.Create(document.Id, destinationWarehouseId, "Replenishment");
        transferInfo.IsSuccess.ShouldBeTrue();

        context.AddRange(document, line, transferInfo.Value);
        await context.SaveChangesAsync();
        return (document, line);
    }

    private static Asset SeedAsset(TestDbContext context, Guid materialId, Guid warehouseId)
    {
        Asset asset = Asset.CreateReceived(
            Guid.NewGuid(), materialId, warehouseId, Guid.NewGuid(),
            $"AST-{Guid.NewGuid():N}"[..16], new DateOnly(2026, 1, 1)).Value;
        context.Assets.Add(asset);
        context.AssetCurrentStatuses.Add(new AssetCurrentStatusView
        {
            AssetId = asset.Id,
            MaterialId = materialId,
            WarehouseId = warehouseId,
            AssetNumber = asset.AssetNumber,
            SerialNumber = asset.SerialNumber,
            CurrentStatus = AssetCurrentStatus.InStock
        });
        return asset;
    }

    private static AddDocumentLineAssetSelectionCommandHandler CreateAddHandler(TestDbContext context)
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionInScopeAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(true);
        return new AddDocumentLineAssetSelectionCommandHandler(
            context, userContext, authorization, Substitute.For<IDatabaseExceptionClassifier>());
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
