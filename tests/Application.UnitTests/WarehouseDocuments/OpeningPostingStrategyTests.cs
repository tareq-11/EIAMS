using Application.Abstractions.Assets;
using Application.Abstractions.Ledger;
using Application.Abstractions.Posting;
using Application.Abstractions.Warehouses;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.DocumentLines;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.UnitsOfMeasure;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.WarehouseDocuments;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SharedKernel;
using Shouldly;

namespace Application.UnitTests.WarehouseDocuments;

/// <summary>
/// BE-INF-BUG-003: the Opening posting disposition check must reject any existing
/// initialization state row (Initialized real, Initialized zero-stock, or Reversed)
/// with the WarehouseAlreadyInitialized domain error, instead of letting a Reversed
/// warehouse reach the unique warehouse_id index at SaveChanges as a raw 500.
/// </summary>
public sealed class OpeningPostingStrategyTests : BaseHandlerTest
{
    private static readonly DateTime PostedAtUtc = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("Initialized")]
    [InlineData("ZeroStock")]
    [InlineData("Reversed")]
    public async Task PrepareAsync_Should_RejectOpening_WhenInitializationStateRowExists(string disposition)
    {
        await using TestDbContext context = CreateDbContext();
        (Warehouse warehouse, WarehouseDocument document, DocumentLine line) = await SeedOpeningAsync(context);

        WarehouseInitializationState state = disposition switch
        {
            "ZeroStock" => WarehouseInitializationState.RecordZeroStock(
                warehouse.Id, new DateOnly(2026, 1, 1), PostedAtUtc, Guid.NewGuid()),
            "Reversed" => ReversedState(warehouse.Id, document.Id),
            _ => WarehouseInitializationState.RecordInitial(
                warehouse.Id, document.Id, new DateOnly(2026, 1, 1), isZeroStock: false, PostedAtUtc, Guid.NewGuid())
        };
        context.WarehouseInitializationStates.Add(state);
        await context.SaveChangesAsync();

        var postingContext = new DocumentPostingContext(
            document, warehouse, [line], Guid.NewGuid(), PostedAtUtc);

        Result<PostingPlan> result = await CreateStrategy(context)
            .PrepareAsync(postingContext, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("OpeningDocuments.WarehouseAlreadyInitialized");
        // The pre-existing row is untouched: no second state row was written.
        (await context.WarehouseInitializationStates.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task PrepareAsync_Should_AllowOpening_WhenNoInitializationStateExists()
    {
        await using TestDbContext context = CreateDbContext();
        (Warehouse warehouse, WarehouseDocument document, DocumentLine line) = await SeedOpeningAsync(context);

        var postingContext = new DocumentPostingContext(
            document, warehouse, [line], Guid.NewGuid(), PostedAtUtc);

        Result<PostingPlan> result = await CreateStrategy(context)
            .PrepareAsync(postingContext, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Movements.Count.ShouldBe(1);
    }

    private static WarehouseInitializationState ReversedState(Guid warehouseId, Guid sourceDocumentId)
    {
        var state = WarehouseInitializationState.RecordInitial(
            warehouseId,
            sourceDocumentId,
            new DateOnly(2026, 1, 1),
            isZeroStock: false,
            PostedAtUtc,
            Guid.NewGuid());
        state.MarkReversed(PostedAtUtc.AddDays(1), Guid.NewGuid()).IsSuccess.ShouldBeTrue();
        return state;
    }

    private static OpeningPostingStrategy CreateStrategy(TestDbContext context)
    {
        ICapabilityCheckService capabilityCheckService = Substitute.For<ICapabilityCheckService>();
        capabilityCheckService.EnsureAllowedBatchAsync(
                Arg.Any<Guid>(), Arg.Any<IEnumerable<Guid>>(), Arg.Any<OperationType>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        IInventoryKeyLock inventoryKeyLock = Substitute.For<IInventoryKeyLock>();
        inventoryKeyLock.AcquireAsync(
                Arg.Any<IEnumerable<(Guid WarehouseId, Guid MaterialId)>>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        return new OpeningPostingStrategy(
            context,
            capabilityCheckService,
            inventoryKeyLock,
            Substitute.For<IReceivedAssetFactory>());
    }

    private static async Task<(Warehouse Warehouse, WarehouseDocument Document, DocumentLine Line)>
        SeedOpeningAsync(TestDbContext context)
    {
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Warehouse", $"W-{Guid.NewGuid():N}"[..8], "Main", true);
        context.Warehouses.Add(warehouse);

        var unitId = Guid.NewGuid();
        var domainId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(unitId, "Piece", "PC", "Count"));
        context.MaterialDomains.Add(MaterialDomain.Create(domainId, "Domain", "DM"));
        context.MaterialCategories.Add(MaterialCategory.Create(categoryId, domainId, null, "Category", "CT"));
        context.MaterialFamilies.Add(MaterialFamily.Create(familyId, categoryId, "Family", "FM"));
        context.Materials.Add(Material.Create(
            materialId, familyId, unitId, "Material", null, $"M-{Guid.NewGuid():N}"[..8],
            MaterialKind.Consumable, TrackingType.Quantity, false, null));

        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), warehouse.Id, DocumentType.Opening, $"OPN-{Guid.NewGuid():N}");
        context.WarehouseDocuments.Add(document);

        DocumentLine line = DocumentLine.Create(
            Guid.NewGuid(),
            document.Id,
            materialId,
            DocumentLineType.Normal,
            5m,
            unitId,
            5m,
            null,
            null,
            null,
            OpeningType.Initial).Value;
        context.DocumentLines.Add(line);

        await context.SaveChangesAsync();
        return (warehouse, document, line);
    }
}
