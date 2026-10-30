using Application.Abstractions.Assets;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Ledger;
using Application.Abstractions.Posting;
using Application.Abstractions.WarehouseDocuments;
using Application.Abstractions.Warehouses;
using Application.InventoryAdjustments.CreateDisposal;
using Application.UnitTests.Abstractions;
using Domain.Assets;
using Domain.Common;
using Domain.DocumentLineAssetSelections;
using Domain.DocumentLines;
using Domain.InventoryAdjustments;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.UnitsOfMeasure;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.UnitTests.M7;

/// <summary>
/// D-ADJ-01 (rule R8): a Disposal adjustment carries exactly ONE asset-backed line. The create
/// command refuses anything else, and the posting gate repeats the rule so a line added after
/// creation cannot slip through - both with the same error code.
/// </summary>
public sealed class DisposalSingleAssetRuleTests : BaseHandlerTest
{
    [Fact]
    public async Task CreateDisposal_Should_Refuse_WhenMoreThanOneAssetIsRequested()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();

        Result<Guid> result = await CreateDisposalHandler(context).Handle(
            new CreateDisposalCommand(warehouseId, [Guid.NewGuid(), Guid.NewGuid()], "Damaged"),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Disposals.SingleAssetRequired");
        result.Error.Type.ShouldBe(ErrorType.Problem);
        (await context.WarehouseDocuments.CountAsync()).ShouldBe(0);
        (await context.DocumentLines.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task CreateDisposal_Should_Refuse_WhenNoAssetIsRequested()
    {
        await using TestDbContext context = CreateDbContext();
        var warehouseId = Guid.NewGuid();

        Result<Guid> result = await CreateDisposalHandler(context).Handle(
            new CreateDisposalCommand(warehouseId, Array.Empty<Guid>(), "Damaged"),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Disposals.SingleAssetRequired");
        (await context.WarehouseDocuments.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task PostingGate_Should_Refuse_WhenDisposalHasMoreThanOneAssetLine()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, List<DocumentLine> lines) = await SeedDisposalAsync(context, assetCount: 2);

        Result<PostingPlan> result = await CreatePostingStrategy(context).PrepareAsync(
            CreatePostingContext(context, document, lines),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Disposals.SingleAssetRequired");
    }

    [Fact]
    public async Task PostingGate_Should_Accept_A_SINGLEAssetDisposal()
    {
        await using TestDbContext context = CreateDbContext();
        (WarehouseDocument document, List<DocumentLine> lines) = await SeedDisposalAsync(context, assetCount: 1);

        Result<PostingPlan> result = await CreatePostingStrategy(context).PrepareAsync(
            CreatePostingContext(context, document, lines),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        MovementDraft movement = result.Value.Movements.Single();
        movement.MovementType.ShouldBe(MovementType.AdjustmentOut);
        movement.QuantityDelta.ShouldBe(-1m);
    }

    private static DocumentPostingContext CreatePostingContext(
        TestDbContext context,
        WarehouseDocument document,
        List<DocumentLine> lines) => new(
        document,
        context.Warehouses.Single(item => item.Id == document.WarehouseId),
        lines,
        Guid.NewGuid(),
        new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));

    private static async Task<(WarehouseDocument Document, List<DocumentLine> Lines)> SeedDisposalAsync(
        TestDbContext context,
        int assetCount)
    {
        var warehouseId = Guid.NewGuid();
        context.Warehouses.Add(Warehouse.Create(
            warehouseId, Guid.NewGuid(), "Warehouse", $"W-{Guid.NewGuid():N}"[..8], "Main", true));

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
            Guid.NewGuid(), warehouseId, DocumentType.Adjustment, $"ADJ-{Guid.NewGuid():N}");
        context.WarehouseDocuments.Add(document);
        context.InventoryAdjustments.Add(InventoryAdjustment.Create(
            document.Id, null, AdjustmentKind.Disposal, "Damaged").Value);

        Result<DocumentLineProvenance> provenance = DocumentLineProvenance.Create(
            material.CatalogVersion, material.MaterialKind, material.TrackingType, unitId);
        provenance.IsSuccess.ShouldBeTrue();

        var lines = new List<DocumentLine>();
        for (int index = 0; index < assetCount; index++)
        {
            var lineId = Guid.NewGuid();
            DocumentLine line = DocumentLine.Create(
                lineId, document.Id, materialId, DocumentLineType.Asset, 1m, unitId, 1m,
                null, null, null, provenance: provenance.Value).Value;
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
            context.DocumentLines.Add(line);
            context.AdjustmentLines.Add(AdjustmentLine.Create(
                lineId, document.Id, -1m, "Damaged", allowZero: true).Value);
            context.DocumentLineAssetSelections.Add(DocumentLineAssetSelection.Create(
                Guid.NewGuid(), document.Id, lineId, asset.Id).Value);
            lines.Add(line);
        }

        await context.SaveChangesAsync();
        return (document, lines);
    }

    private static CreateDisposalCommandHandler CreateDisposalHandler(TestDbContext context)
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);
        authorization.HasPermissionInScopeAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(true);
        authorization.CanAccessWarehouseAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(true);
        return new CreateDisposalCommandHandler(
            context,
            userContext,
            authorization,
            Substitute.For<IWarehouseDocumentDraftFactory>(),
            Substitute.For<IApplicationTransaction>(),
            Substitute.For<IAssetKeyLock>(),
            Substitute.For<IAssetLifecycleGuard>(),
            Substitute.For<IDatabaseExceptionClassifier>());
    }

    private static AdjustmentPostingStrategy CreatePostingStrategy(TestDbContext context)
    {
        ICapabilityCheckService capabilityCheckService = Substitute.For<ICapabilityCheckService>();
        capabilityCheckService.EnsureAllowedBatchAsync(
                Arg.Any<Guid>(), Arg.Any<IEnumerable<Guid>>(), Arg.Any<OperationType>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        return new AdjustmentPostingStrategy(
            context, capabilityCheckService, Substitute.For<IAssetKeyLock>());
    }
}
