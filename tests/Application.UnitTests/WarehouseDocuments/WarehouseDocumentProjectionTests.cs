using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Pagination;
using Application.Abstractions.Recipients;
using Application.UnitTests.Abstractions;
using Application.WarehouseDocuments.GetById;
using Application.WarehouseDocuments.GetList;
using Domain.Common;
using Domain.DocumentLines;
using Domain.Materials;
using Domain.UnitsOfMeasure;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using SharedKernel;

namespace Application.UnitTests.WarehouseDocuments;

public sealed class WarehouseDocumentProjectionTests : BaseHandlerTest
{
    [Fact]
    public async Task ListAndDetail_ShouldCarryOpeningFields_ForOpeningDocument()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        var asOfDate = new DateOnly(2026, 1, 15);
        WarehouseDocument opening = await SeedDocumentAsync(
            context, DocumentType.Opening, asOfDate, zeroStock: true);
        await SeedDocumentAsync(context, DocumentType.Receiving, null);

        // Act
        Result<PagedResult<WarehouseDocumentResponse>> list = await ListHandler(context).Handle(
            new GetWarehouseDocumentsQuery(null, null, null, null, null, null, null, null, 1, 20),
            CancellationToken.None);
        Result<WarehouseDocumentDetailsResponse> detail = await DetailHandler(context).Handle(
            new GetWarehouseDocumentByIdQuery(opening.Id), CancellationToken.None);

        // Assert: opening document carries both fields on list and detail.
        list.IsSuccess.ShouldBeTrue();
        WarehouseDocumentResponse listed = list.Value.Items.Single(item => item.Id == opening.Id);
        listed.OpeningAsOfDate.ShouldBe(asOfDate);
        listed.OpeningIsZeroStock.ShouldBeTrue();
        detail.IsSuccess.ShouldBeTrue();
        detail.Value.OpeningAsOfDate.ShouldBe(asOfDate);
        detail.Value.OpeningIsZeroStock.ShouldBeTrue();
    }

    [Fact]
    public async Task ListAndDetail_ShouldCarryNullOpeningDateAndFalseZeroStock_ForNonOpeningDocument()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        WarehouseDocument receiving = await SeedDocumentAsync(context, DocumentType.Receiving, null);

        // Act
        Result<PagedResult<WarehouseDocumentResponse>> list = await ListHandler(context).Handle(
            new GetWarehouseDocumentsQuery(null, null, null, null, null, null, null, null, 1, 20),
            CancellationToken.None);
        Result<WarehouseDocumentDetailsResponse> detail = await DetailHandler(context).Handle(
            new GetWarehouseDocumentByIdQuery(receiving.Id), CancellationToken.None);

        // Assert: non-opening documents stay null/false, matching the domain defaults.
        list.IsSuccess.ShouldBeTrue();
        WarehouseDocumentResponse listed = list.Value.Items.Single(item => item.Id == receiving.Id);
        listed.OpeningAsOfDate.ShouldBeNull();
        listed.OpeningIsZeroStock.ShouldBeFalse();
        detail.IsSuccess.ShouldBeTrue();
        detail.Value.OpeningAsOfDate.ShouldBeNull();
        detail.Value.OpeningIsZeroStock.ShouldBeFalse();
    }

    [Fact]
    public async Task Detail_ShouldReturnLinesInCreatedOrder_WhenInsertedOutOfOrder()
    {
        // Arrange: lines are seeded newest-first so insertion order differs from canonical order.
        await using TestDbContext context = CreateDbContext();
        (Warehouse warehouse, Guid materialId, Guid unitId) = await SeedCatalogAsync(context);
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), warehouse.Id, DocumentType.Receiving, $"DOC-{Guid.NewGuid():N}"[..16]);
        context.WarehouseDocuments.Add(document);
        var baseTime = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        DocumentLine newest = Line(document.Id, materialId, unitId, baseTime.AddMinutes(2));
        DocumentLine oldest = Line(document.Id, materialId, unitId, baseTime);
        DocumentLine middle = Line(document.Id, materialId, unitId, baseTime.AddMinutes(1));
        context.DocumentLines.AddRange(newest, oldest, middle);
        await context.SaveChangesAsync();

        // Act
        Result<WarehouseDocumentDetailsResponse> detail = await DetailHandler(context).Handle(
            new GetWarehouseDocumentByIdQuery(document.Id), CancellationToken.None);

        // Assert: CreatedAtUtc then Id, the canonical line ordering used across the slice.
        detail.IsSuccess.ShouldBeTrue();
        detail.Value.Lines.Select(line => line.Id).ShouldBe(
            [oldest.Id, middle.Id, newest.Id]);
    }

    private static GetWarehouseDocumentsQueryHandler ListHandler(TestDbContext context)
    {
        IScopeAuthorizationService authorization = Authorization();
        authorization.GetWarehousePermissionScopeAsync(
                Arg.Any<Guid>(), PermissionCodes.WarehouseDocuments.View, Arg.Any<CancellationToken>())
            .Returns(new WarehousePermissionScope(true, new HashSet<Guid>()));
        return new GetWarehouseDocumentsQueryHandler(context, UserContext(), authorization);
    }

    private static GetWarehouseDocumentByIdQueryHandler DetailHandler(TestDbContext context)
    {
        IScopeAuthorizationService authorization = Authorization();
        authorization.CanAccessWarehouseAsync(
                Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(true);
        return new GetWarehouseDocumentByIdQueryHandler(
            context, UserContext(), authorization, Substitute.For<ICounterpartResolver>());
    }

    private static IScopeAuthorizationService Authorization()
    {
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionAsync(
                Arg.Any<Guid>(), PermissionCodes.WarehouseDocuments.View, Arg.Any<CancellationToken>())
            .Returns(true);
        return authorization;
    }

    private static IUserContext UserContext()
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        return userContext;
    }

    private static async Task<(Warehouse Warehouse, Guid MaterialId, Guid UnitId)>
        SeedCatalogAsync(TestDbContext context)
    {
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Warehouse", $"W-{Guid.NewGuid():N}"[..8], "Main", true);
        var unitId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        context.Warehouses.Add(warehouse);
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(unitId, "Piece", "PC", "Count"));
        context.Materials.Add(Material.Create(
            materialId, Guid.NewGuid(), unitId, "Material", null, $"M-{Guid.NewGuid():N}"[..8],
            MaterialKind.Consumable, TrackingType.Quantity, false, null));
        await context.SaveChangesAsync();
        return (warehouse, materialId, unitId);
    }

    private static async Task<WarehouseDocument> SeedDocumentAsync(
        TestDbContext context, DocumentType type, DateOnly? asOfDate, bool zeroStock = false)
    {
        (Warehouse warehouse, Guid _, Guid _) = await SeedCatalogAsync(context);
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), warehouse.Id, type, $"DOC-{Guid.NewGuid():N}"[..16]);
        if (asOfDate.HasValue)
        {
            document.SetOpeningAsOfDate(asOfDate.Value).IsSuccess.ShouldBeTrue();
        }

        if (zeroStock)
        {
            document.MarkZeroStockInitialization();
        }

        context.WarehouseDocuments.Add(document);
        await context.SaveChangesAsync();
        return document;
    }

    private static DocumentLine Line(Guid documentId, Guid materialId, Guid unitId, DateTime createdAtUtc)
    {
        DocumentLine line = DocumentLine.Create(
            Guid.NewGuid(), documentId, materialId, DocumentLineType.Normal,
            1m, unitId, 1m, null, null, null).Value;
        line.CreatedAtUtc = createdAtUtc;
        return line;
    }
}
