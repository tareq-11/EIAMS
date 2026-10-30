using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Pagination;
using Application.Abstractions.Sorting;
using Application.StockMovements.GetList;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.Materials;
using Domain.StockMovements;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using FluentValidation.TestHelper;
using NSubstitute;
using SharedKernel;
using SortDirection = Application.Abstractions.Sorting.SortDirection;

namespace Application.UnitTests.StockMovements;

public sealed class GetStockMovementsQueryHandlerTests : BaseHandlerTest
{
    private static readonly Guid MovementOneId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid MovementTwoId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid MovementThreeId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly DateTime FirstPosting = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime SecondPosting = new(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime ThirdPosting = new(2026, 1, 3, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(StockMovementSortField.PostedAt, SortDirection.Descending, "Three,Two,One")]
    [InlineData(StockMovementSortField.PostedAt, SortDirection.Ascending, "One,Two,Three")]
    [InlineData(StockMovementSortField.WarehouseDisplayName, SortDirection.Ascending, "One,Two,Three")]
    [InlineData(StockMovementSortField.WarehouseDisplayName, SortDirection.Descending, "Three,Two,One")]
    [InlineData(StockMovementSortField.MaterialDisplayName, SortDirection.Ascending, "One,Two,Three")]
    [InlineData(StockMovementSortField.MaterialDisplayName, SortDirection.Descending, "Three,Two,One")]
    [InlineData(StockMovementSortField.MovementType, SortDirection.Ascending, "Three,One,Two")]
    [InlineData(StockMovementSortField.MovementType, SortDirection.Descending, "Two,One,Three")]
    [InlineData(StockMovementSortField.QuantityDelta, SortDirection.Ascending, "Two,One,Three")]
    [InlineData(StockMovementSortField.QuantityDelta, SortDirection.Descending, "Three,One,Two")]
    public async Task Handle_ShouldOrderByEveryContractSortFieldInBothDirections(
        StockMovementSortField sortBy,
        SortDirection sortDirection,
        string expected)
    {
        await using TestDbContext context = CreateDbContext();
        SeedContractFixture(context);
        await context.SaveChangesAsync();
        GetStockMovementsQueryHandler handler = CreateHandler(context, EnterpriseScope());

        Result<PagedResult<StockMovementResponse>> result = await handler.Handle(
            Query(sortBy: sortBy, sortDirection: sortDirection),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        Describe(result.Value.Items).ShouldBe(expected);
    }

    [Fact]
    public async Task Handle_ShouldDefaultToPostedAtDescendingWithMovementIdDescendingTieBreak()
    {
        await using TestDbContext context = CreateDbContext();
        Guid warehouseId = AddWarehouse(context, "Alpha");
        Guid documentId = AddDocument(context, warehouseId, "DOC-DEFAULT");
        AddMovement(context, warehouseId, documentId, MovementOneId, MovementType.Receipt, 1m, FirstPosting);
        AddMovement(context, warehouseId, documentId, MovementTwoId, MovementType.Receipt, 2m, FirstPosting);
        await context.SaveChangesAsync();
        GetStockMovementsQueryHandler handler = CreateHandler(context, EnterpriseScope());

        Result<PagedResult<StockMovementResponse>> result = await handler.Handle(
            Query(),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Items.Select(movement => movement.Id)
            .ShouldBe([MovementTwoId, MovementOneId]);
    }

    [Fact]
    public async Task Handle_ShouldKeepTheMovementIdTieBreakAscendingWhenPostedAtIsSelectedAscending()
    {
        await using TestDbContext context = CreateDbContext();
        Guid warehouseId = AddWarehouse(context, "Alpha");
        Guid documentId = AddDocument(context, warehouseId, "DOC-ASCENDING");
        AddMovement(context, warehouseId, documentId, MovementOneId, MovementType.Receipt, 1m, FirstPosting);
        AddMovement(context, warehouseId, documentId, MovementTwoId, MovementType.Receipt, 2m, FirstPosting);
        await context.SaveChangesAsync();
        GetStockMovementsQueryHandler handler = CreateHandler(context, EnterpriseScope());

        Result<PagedResult<StockMovementResponse>> result = await handler.Handle(
            Query(sortBy: StockMovementSortField.PostedAt, sortDirection: SortDirection.Ascending),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Items.Select(movement => movement.Id)
            .ShouldBe([MovementOneId, MovementTwoId]);
    }

    [Fact]
    public async Task Handle_ShouldEndEveryOtherSortWithPostedAtDescendingThenMovementIdDescending()
    {
        await using TestDbContext context = CreateDbContext();
        Guid warehouseId = AddWarehouse(context, "Alpha");
        Guid documentId = AddDocument(context, warehouseId, "DOC-TAIL");
        AddMovement(context, warehouseId, documentId, MovementOneId, MovementType.Receipt, 7m, FirstPosting);
        AddMovement(context, warehouseId, documentId, MovementTwoId, MovementType.Issue, 7m, SecondPosting);
        await context.SaveChangesAsync();
        GetStockMovementsQueryHandler handler = CreateHandler(context, EnterpriseScope());

        Result<PagedResult<StockMovementResponse>> result = await handler.Handle(
            Query(sortBy: StockMovementSortField.WarehouseDisplayName, sortDirection: SortDirection.Ascending),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Items.Select(movement => movement.Id)
            .ShouldBe([MovementTwoId, MovementOneId]);
    }

    [Fact]
    public async Task Handle_ShouldRestrictToAuthorizedWarehousesBeforeSorting()
    {
        await using TestDbContext context = CreateDbContext();
        Guid allowedWarehouseId = AddWarehouse(context, "Alpha");
        Guid deniedWarehouseId = AddWarehouse(context, "Bravo");
        AddMovement(
            context,
            allowedWarehouseId,
            AddDocument(context, allowedWarehouseId, "DOC-ALPHA"),
            MovementOneId,
            MovementType.Receipt,
            1m,
            FirstPosting);
        AddMovement(
            context,
            deniedWarehouseId,
            AddDocument(context, deniedWarehouseId, "DOC-BRAVO"),
            MovementTwoId,
            MovementType.Receipt,
            1m,
            SecondPosting);
        await context.SaveChangesAsync();
        GetStockMovementsQueryHandler handler = CreateHandler(
            context,
            new WarehousePermissionScope(false, new HashSet<Guid> { allowedWarehouseId }));

        Result<PagedResult<StockMovementResponse>> result = await handler.Handle(
            Query(),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.TotalItems.ShouldBe(1);
        result.Value.Items.Single().Id.ShouldBe(MovementOneId);
    }

    [Fact]
    public void GetStockMovementsQueryValidator_ShouldRejectUndefinedSortValues()
    {
        var validator = new GetStockMovementsQueryValidator();

        TestValidationResult<GetStockMovementsQuery> sortBy = validator.TestValidate(
            Query(sortBy: (StockMovementSortField)99));
        TestValidationResult<GetStockMovementsQuery> sortDirection = validator.TestValidate(
            Query(sortDirection: (SortDirection)99));

        sortBy.ShouldHaveValidationErrorFor(query => query.SortBy);
        sortDirection.ShouldHaveValidationErrorFor(query => query.SortDirection);
    }

    [Theory]
    [InlineData(StockMovementSortField.PostedAt, SortDirection.Ascending)]
    [InlineData(StockMovementSortField.WarehouseDisplayName, SortDirection.Descending)]
    [InlineData(StockMovementSortField.MaterialDisplayName, SortDirection.Ascending)]
    [InlineData(StockMovementSortField.MovementType, SortDirection.Descending)]
    [InlineData(StockMovementSortField.QuantityDelta, SortDirection.Ascending)]
    public void GetStockMovementsQueryValidator_ShouldAcceptEveryContractSortValue(
        StockMovementSortField sortBy,
        SortDirection sortDirection)
    {
        var validator = new GetStockMovementsQueryValidator();

        validator.TestValidate(Query(sortBy: sortBy, sortDirection: sortDirection))
            .ShouldNotHaveAnyValidationErrors();
    }

    private static GetStockMovementsQuery Query(
        StockMovementSortField? sortBy = null,
        SortDirection? sortDirection = null) =>
        new(null, null, null, null, null, null, null, 1, 20, sortBy, sortDirection);

    private static string Describe(IEnumerable<StockMovementResponse> items) =>
        string.Join(",", items.Select(movement => Rank(movement.Id)));

    private static string Rank(Guid id)
    {
        if (id == MovementOneId)
        {
            return "One";
        }

        return id == MovementTwoId ? "Two" : "Three";
    }

    private static void SeedContractFixture(TestDbContext context)
    {
        Guid oneWarehouseId = AddWarehouse(context, "Alpha");
        Guid twoWarehouseId = AddWarehouse(context, "Bravo");
        Guid threeWarehouseId = AddWarehouse(context, "Charlie");

        AddMovement(
            context,
            oneWarehouseId,
            AddDocument(context, oneWarehouseId, "DOC-ONE"),
            MovementOneId,
            MovementType.Receipt,
            5m,
            FirstPosting,
            materialNameAr: "مادة ألف");

        AddMovement(
            context,
            twoWarehouseId,
            AddDocument(context, twoWarehouseId, "DOC-TWO"),
            MovementTwoId,
            MovementType.TransferIn,
            -2m,
            SecondPosting,
            materialNameAr: "مادة باء");

        AddMovement(
            context,
            threeWarehouseId,
            AddDocument(context, threeWarehouseId, "DOC-THREE"),
            MovementThreeId,
            MovementType.Issue,
            9m,
            ThirdPosting,
            materialNameAr: "مادة جيم");
    }

    private static Guid AddWarehouse(TestDbContext context, string name)
    {
        var warehouse = Warehouse.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            name,
            $"WH-{name}",
            "Main",
            true);
        context.Warehouses.Add(warehouse);

        return warehouse.Id;
    }

    private static Guid AddDocument(TestDbContext context, Guid warehouseId, string referenceNumber)
    {
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(),
            warehouseId,
            DocumentType.Transfer,
            referenceNumber);
        context.WarehouseDocuments.Add(document);

        return document.Id;
    }

    private static void AddMovement(
        TestDbContext context,
        Guid warehouseId,
        Guid documentId,
        Guid movementId,
        MovementType movementType,
        decimal quantityDelta,
        DateTime postedAtUtc,
        string materialNameAr = "مادة")
    {
        var material = Material.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            materialNameAr,
            materialNameAr,
            $"MAT-{materialNameAr}",
            MaterialKind.Consumable,
            TrackingType.Quantity,
            false,
            null);
        context.Materials.Add(material);

        StockMovement movement = StockMovement.Create(
                movementId,
                warehouseId,
                material.Id,
                documentId,
                Guid.NewGuid(),
                movementType,
                quantityDelta,
                Guid.NewGuid(),
                postedAtUtc)
            .Value;
        context.StockMovements.Add(movement);
    }

    private static WarehousePermissionScope EnterpriseScope() =>
        new(true, new HashSet<Guid>());

    private static GetStockMovementsQueryHandler CreateHandler(
        TestDbContext context,
        WarehousePermissionScope scope)
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);
        authorization.GetWarehousePermissionScopeAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(scope);
        return new GetStockMovementsQueryHandler(context, userContext, authorization);
    }
}
