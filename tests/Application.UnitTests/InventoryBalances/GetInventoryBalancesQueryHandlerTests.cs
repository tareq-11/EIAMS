using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Pagination;
using Application.Abstractions.Sorting;
using Application.InventoryBalances.GetList;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.InventoryBalances;
using Domain.Materials;
using Domain.WarehouseMaterialSettings;
using Domain.Warehouses;
using NSubstitute;
using SharedKernel;
using SortDirection = Application.Abstractions.Sorting.SortDirection;

namespace Application.UnitTests.InventoryBalances;

public sealed class GetInventoryBalancesQueryHandlerTests : BaseHandlerTest
{
    private static readonly DateTime Origin = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Handle_ShouldProjectEveryLowStockStateFromTheMatchingSetting()
    {
        await using TestDbContext context = CreateDbContext();
        Warehouse warehouse = AddWarehouse(context, "A");
        Material missing = AddMaterial(context, "MISSING");
        Material atThreshold = AddMaterial(context, "AT");
        Material aboveThreshold = AddMaterial(context, "ABOVE");
        Material inactive = AddMaterial(context, "INACTIVE");
        AddBalance(context, warehouse, missing.Id, 4m);
        AddBalance(context, warehouse, atThreshold.Id, 5m);
        AddBalance(context, warehouse, aboveThreshold.Id, 6m);
        AddBalance(context, warehouse, inactive.Id, 1m);
        AddSetting(context, warehouse, atThreshold, 5m);
        AddSetting(context, warehouse, aboveThreshold, 5m);
        AddSetting(context, warehouse, inactive, 1m).SetStatus(Status.Inactive);
        await context.SaveChangesAsync();
        GetInventoryBalancesQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(true, new HashSet<Guid>()));

        Result<PagedResult<InventoryBalanceResponse>> result = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, null, null, null), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.TotalItems.ShouldBe(4);
        result.Value.Items.Single(item => item.MaterialCode == "MISSING").LowStock
            .ShouldBe(new LowStockProjectionResponse(LowStockState.NotConfigured, null));
        result.Value.Items.Single(item => item.MaterialCode == "AT").LowStock
            .ShouldBe(new LowStockProjectionResponse(LowStockState.Low, 5m));
        result.Value.Items.Single(item => item.MaterialCode == "ABOVE").LowStock
            .ShouldBe(new LowStockProjectionResponse(LowStockState.Sufficient, 5m));
        result.Value.Items.Single(item => item.MaterialCode == "INACTIVE").LowStock
            .ShouldBe(new LowStockProjectionResponse(LowStockState.Disabled, null));
    }

    [Fact]
    public async Task Handle_ShouldTreatAnActiveZeroThresholdAsLowOnlyAtZeroQuantity()
    {
        await using TestDbContext context = CreateDbContext();
        Warehouse warehouse = AddWarehouse(context, "A");
        Material empty = AddMaterial(context, "EMPTY");
        Material stocked = AddMaterial(context, "STOCKED");
        AddBalance(context, warehouse, empty.Id, 0m);
        AddBalance(context, warehouse, stocked.Id, 0.001m);
        AddSetting(context, warehouse, empty, 0m);
        AddSetting(context, warehouse, stocked, 0m);
        await context.SaveChangesAsync();
        GetInventoryBalancesQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(true, new HashSet<Guid>()));

        Result<PagedResult<InventoryBalanceResponse>> result = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, null, null, null), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Items.Single(item => item.MaterialCode == "EMPTY").LowStock
            .ShouldBe(new LowStockProjectionResponse(LowStockState.Low, 0m));
        result.Value.Items.Single(item => item.MaterialCode == "STOCKED").LowStock
            .ShouldBe(new LowStockProjectionResponse(LowStockState.Sufficient, 0m));
    }

    [Fact]
    public async Task Handle_ShouldApplyTheLowStockStateFilterBeforePagination()
    {
        await using TestDbContext context = CreateDbContext();
        Warehouse warehouse = AddWarehouse(context, "A");
        Material low = AddMaterial(context, "LOW");
        Material sufficient = AddMaterial(context, "SUFFICIENT");
        Material unconfigured = AddMaterial(context, "UNCONFIGURED");
        Material disabled = AddMaterial(context, "DISABLED");
        AddBalance(context, warehouse, low.Id, 1m);
        AddBalance(context, warehouse, sufficient.Id, 9m);
        AddBalance(context, warehouse, unconfigured.Id, 9m);
        AddBalance(context, warehouse, disabled.Id, 1m);
        AddSetting(context, warehouse, low, 2m);
        AddSetting(context, warehouse, sufficient, 2m);
        AddSetting(context, warehouse, disabled, 2m).SetStatus(Status.Inactive);
        await context.SaveChangesAsync();
        GetInventoryBalancesQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(true, new HashSet<Guid>()));

        Result<PagedResult<InventoryBalanceResponse>> lowResult = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, null, null, LowStockState.Low),
            CancellationToken.None);

        lowResult.IsSuccess.ShouldBeTrue();
        lowResult.Value.TotalItems.ShouldBe(1);
        lowResult.Value.Items.Single().MaterialCode.ShouldBe("LOW");

        Result<PagedResult<InventoryBalanceResponse>> disabledResult = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 1, null, null, LowStockState.Disabled),
            CancellationToken.None);

        disabledResult.Value.TotalItems.ShouldBe(1);
        disabledResult.Value.Items.Count.ShouldBe(1);
        disabledResult.Value.Items[0].MaterialCode.ShouldBe("DISABLED");

        Result<PagedResult<InventoryBalanceResponse>> unconfiguredResult = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, null, null, LowStockState.NotConfigured),
            CancellationToken.None);

        unconfiguredResult.Value.TotalItems.ShouldBe(1);
        unconfiguredResult.Value.Items.Single().MaterialCode.ShouldBe("UNCONFIGURED");

        Result<PagedResult<InventoryBalanceResponse>> sufficientResult = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, null, null, LowStockState.Sufficient),
            CancellationToken.None);

        sufficientResult.Value.TotalItems.ShouldBe(1);
        sufficientResult.Value.Items.Single().MaterialCode.ShouldBe("SUFFICIENT");

        Result<PagedResult<InventoryBalanceResponse>> allStates = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, null, null, null), CancellationToken.None);

        allStates.Value.TotalItems.ShouldBe(4);
    }

    [Fact]
    public async Task Handle_ShouldApplyTheLowStockStateFilterAfterEffectiveScopeRestriction()
    {
        await using TestDbContext context = CreateDbContext();
        Warehouse allowed = AddWarehouse(context, "A");
        Warehouse outside = AddWarehouse(context, "B");
        Material inside = AddMaterial(context, "INSIDE");
        Material outsideMaterial = AddMaterial(context, "OUTSIDE");
        AddBalance(context, allowed, inside.Id, 1m);
        AddBalance(context, outside, outsideMaterial.Id, 1m);
        AddSetting(context, allowed, inside, 2m);
        AddSetting(context, outside, outsideMaterial, 2m);
        await context.SaveChangesAsync();
        GetInventoryBalancesQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(false, new HashSet<Guid> { allowed.Id }));

        Result<PagedResult<InventoryBalanceResponse>> result = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, null, null, LowStockState.Low),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.TotalItems.ShouldBe(1);
        result.Value.Items.Single().WarehouseId.ShouldBe(allowed.Id);
    }

    [Theory]
    [InlineData(null, null, new[] { "FIRST", "THIRD", "SECOND" })]
    [InlineData(InventoryBalanceSortField.WarehouseDisplayName, SortDirection.Ascending,
        new[] { "FIRST", "THIRD", "SECOND" })]
    [InlineData(InventoryBalanceSortField.WarehouseDisplayName, SortDirection.Descending,
        new[] { "SECOND", "FIRST", "THIRD" })]
    [InlineData(InventoryBalanceSortField.MaterialDisplayName, SortDirection.Ascending,
        new[] { "FIRST", "SECOND", "THIRD" })]
    [InlineData(InventoryBalanceSortField.MaterialDisplayName, SortDirection.Descending,
        new[] { "THIRD", "SECOND", "FIRST" })]
    [InlineData(InventoryBalanceSortField.Quantity, SortDirection.Ascending,
        new[] { "SECOND", "THIRD", "FIRST" })]
    [InlineData(InventoryBalanceSortField.Quantity, SortDirection.Descending,
        new[] { "FIRST", "THIRD", "SECOND" })]
    [InlineData(InventoryBalanceSortField.LastUpdated, SortDirection.Ascending,
        new[] { "FIRST", "THIRD", "SECOND" })]
    [InlineData(InventoryBalanceSortField.LastUpdated, SortDirection.Descending,
        new[] { "SECOND", "THIRD", "FIRST" })]
    public async Task Handle_ShouldSortOnTheSelectedFieldInBothDirections(
        InventoryBalanceSortField? sortBy,
        SortDirection? sortDirection,
        string[] expected)
    {
        await using TestDbContext context = CreateDbContext();
        Warehouse alpha = AddWarehouse(context, "A");
        Warehouse beta = AddWarehouse(context, "B");
        Material first = AddMaterial(context, "FIRST");
        Material second = AddMaterial(context, "SECOND");
        Material third = AddMaterial(context, "THIRD");
        AddBalance(context, alpha, first.Id, 9m, Origin);
        AddBalance(context, alpha, third.Id, 5m, Origin.AddMinutes(1));
        AddBalance(context, beta, second.Id, 2m, Origin.AddMinutes(2));
        await context.SaveChangesAsync();
        GetInventoryBalancesQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(true, new HashSet<Guid>()));

        Result<PagedResult<InventoryBalanceResponse>> result = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, sortBy, sortDirection, null),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Items.Select(item => item.MaterialCode).ShouldBe(expected);
    }

    [Fact]
    public async Task Handle_ShouldBreakEqualSortKeysByMaterialDisplayNameThenBalanceId()
    {
        await using TestDbContext context = CreateDbContext();
        Warehouse warehouse = AddWarehouse(context, "A");
        Material alpha = AddMaterial(context, "ALPHA", "مادة ألف");
        Material beta = AddMaterial(context, "BETA", "مادة باء");
        Material duplicateName = AddMaterial(context, "BETA-COPY", "مادة باء");
        AddBalance(context, warehouse, alpha.Id, 4m);
        AddBalance(context, warehouse, beta.Id, 4m);
        AddBalance(context, warehouse, duplicateName.Id, 4m);
        await context.SaveChangesAsync();
        GetInventoryBalancesQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(true, new HashSet<Guid>()));

        Result<PagedResult<InventoryBalanceResponse>> defaultOrder = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, null, null, null), CancellationToken.None);
        Result<PagedResult<InventoryBalanceResponse>> quantityOrder = await handler.Handle(
            new GetInventoryBalancesQuery(
                null, null, null, 1, 20, InventoryBalanceSortField.Quantity, SortDirection.Ascending, null),
            CancellationToken.None);

        defaultOrder.Value.Items[0].MaterialCode.ShouldBe("ALPHA");
        quantityOrder.Value.Items[0].MaterialCode.ShouldBe("ALPHA");

        // The two rows share a display name, so only the immutable balance id can order them.
        foreach (PagedResult<InventoryBalanceResponse> page in new[] { defaultOrder.Value, quantityOrder.Value })
        {
            InventoryBalanceResponse first = page.Items[1];
            InventoryBalanceResponse second = page.Items[2];
            first.MaterialNameAr.ShouldBe(second.MaterialNameAr);
            new[] { first.MaterialCode, second.MaterialCode }.ShouldBe(["BETA", "BETA-COPY"], ignoreOrder: true);
            first.Id.CompareTo(second.Id).ShouldBeLessThan(0);
        }
    }

    [Fact]
    public async Task Handle_ShouldKeepPaginationStableAcrossPageRequests()
    {
        await using TestDbContext context = CreateDbContext();
        Warehouse warehouse = AddWarehouse(context, "A");
        for (int index = 0; index < 5; index++)
        {
            Material material = AddMaterial(context, $"SHARED-{index}");
            AddBalance(context, warehouse, material.Id, index, Origin.AddMinutes(index));
        }

        await context.SaveChangesAsync();
        GetInventoryBalancesQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(true, new HashSet<Guid>()));

        Result<PagedResult<InventoryBalanceResponse>> allRows = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, null, null, null), CancellationToken.None);
        Result<PagedResult<InventoryBalanceResponse>> firstPage = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 2, null, null, null), CancellationToken.None);
        Result<PagedResult<InventoryBalanceResponse>> secondPage = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 2, 2, null, null, null), CancellationToken.None);

        firstPage.Value.TotalItems.ShouldBe(5);
        Guid[] ordered = allRows.Value.Items.Select(item => item.Id).ToArray();
        firstPage.Value.Items.Select(item => item.Id).ShouldBe(ordered[..2]);
        secondPage.Value.Items.Select(item => item.Id).ShouldBe(ordered[2..4]);
    }

    [Fact]
    public async Task Handle_ShouldReturnEmptyPageWhenPermissionExistsButUserHasNoWarehouseScope()
    {
        await using TestDbContext context = CreateDbContext();
        GetInventoryBalancesQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(false, new HashSet<Guid>()));

        Result<PagedResult<InventoryBalanceResponse>> result = await handler.Handle(
            new GetInventoryBalancesQuery(null, null, null, 1, 20, null, null, null), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Items.ShouldBeEmpty();
        result.Value.TotalItems.ShouldBe(0);
    }

    private static Warehouse AddWarehouse(TestDbContext context, string suffix)
    {
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), Guid.NewGuid(), $"Warehouse {suffix}", $"WH-{suffix}", "Main", true);
        context.Warehouses.Add(warehouse);
        return warehouse;
    }

    private static Material AddMaterial(TestDbContext context, string code, string? nameAr = null)
    {
        var material = Material.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), nameAr ?? $"مادة {code}", $"Material {code}", code,
            MaterialKind.Consumable, TrackingType.Quantity, false, null);
        context.Materials.Add(material);
        return material;
    }

    private static WarehouseMaterialSetting AddSetting(
        TestDbContext context,
        Warehouse warehouse,
        Material material,
        decimal minQuantity)
    {
        WarehouseMaterialSetting setting = WarehouseMaterialSetting.Create(
            Guid.NewGuid(), warehouse.Id, material.Id, minQuantity, 999m).Value;
        context.WarehouseMaterialSettings.Add(setting);
        return setting;
    }

    private static void AddBalance(
        TestDbContext context,
        Warehouse warehouse,
        Guid materialId,
        decimal quantity,
        DateTime? lastUpdatedUtc = null)
    {
        DateTime now = lastUpdatedUtc ?? DateTime.UtcNow;
        var balance = InventoryBalance.CreateZero(Guid.NewGuid(), warehouse.Id, materialId, now);
        balance.SetQuantity(quantity, now).IsSuccess.ShouldBeTrue();
        context.InventoryBalances.Add(balance);
    }

    private static GetInventoryBalancesQueryHandler CreateHandler(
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
        return new GetInventoryBalancesQueryHandler(context, userContext, authorization);
    }
}
