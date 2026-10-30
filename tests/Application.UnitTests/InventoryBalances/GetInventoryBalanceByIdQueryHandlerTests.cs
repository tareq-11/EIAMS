using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.InventoryBalances.GetById;
using Application.InventoryBalances.GetList;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.InventoryBalances;
using Domain.Materials;
using Domain.WarehouseMaterialSettings;
using Domain.Warehouses;
using NSubstitute;
using SharedKernel;

namespace Application.UnitTests.InventoryBalances;

public sealed class GetInventoryBalanceByIdQueryHandlerTests : BaseHandlerTest
{
    [Fact]
    public async Task Handle_ShouldReturnTheBalanceWithItsLowStockProjection()
    {
        await using TestDbContext context = CreateDbContext();
        Warehouse warehouse = AddWarehouse(context, "A");
        Material material = AddMaterial(context, "AT");
        InventoryBalance balance = AddBalance(context, warehouse, material.Id, 2m);
        AddSetting(context, warehouse, material, 3m);
        await context.SaveChangesAsync();
        GetInventoryBalanceByIdQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(true, new HashSet<Guid>()));

        Result<InventoryBalanceResponse> result = await handler.Handle(
            new GetInventoryBalanceByIdQuery(balance.Id), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.ShouldBe(balance.Id);
        result.Value.WarehouseId.ShouldBe(warehouse.Id);
        result.Value.MaterialId.ShouldBe(material.Id);
        result.Value.LowStock.ShouldBe(new LowStockProjectionResponse(LowStockState.Low, 3m));
    }

    [Fact]
    public async Task Handle_ShouldReturnNotFoundWhenUserHasNoEffectiveWarehouseScope()
    {
        await using TestDbContext context = CreateDbContext();
        GetInventoryBalanceByIdQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(false, new HashSet<Guid>()));
        var missingBalanceId = Guid.NewGuid();

        Result<InventoryBalanceResponse> result = await handler.Handle(
            new GetInventoryBalanceByIdQuery(missingBalanceId), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(InventoryBalanceErrors.NotFound(missingBalanceId));
    }

    [Fact]
    public async Task Handle_ShouldFailNotFoundForAnUnknownBalance()
    {
        await using TestDbContext context = CreateDbContext();
        GetInventoryBalanceByIdQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(true, new HashSet<Guid>()));
        var missing = Guid.NewGuid();

        Result<InventoryBalanceResponse> result = await handler.Handle(
            new GetInventoryBalanceByIdQuery(missing), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(InventoryBalanceErrors.NotFound(missing));
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task Handle_ShouldAnswerNotFoundRatherThanForbiddenForABalanceOutsideScope()
    {
        await using TestDbContext context = CreateDbContext();
        Warehouse allowed = AddWarehouse(context, "A");
        Warehouse outside = AddWarehouse(context, "B");
        Material material = AddMaterial(context, "OUTSIDE");
        InventoryBalance outsideBalance = AddBalance(context, outside, material.Id, 1m);
        AddSetting(context, allowed, material, 5m);
        await context.SaveChangesAsync();
        GetInventoryBalanceByIdQueryHandler handler = CreateHandler(
            context, new WarehousePermissionScope(false, new HashSet<Guid> { allowed.Id }));

        Result<InventoryBalanceResponse> result = await handler.Handle(
            new GetInventoryBalanceByIdQuery(outsideBalance.Id), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(InventoryBalanceErrors.NotFound(outsideBalance.Id));
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    private static Warehouse AddWarehouse(TestDbContext context, string suffix)
    {
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), Guid.NewGuid(), $"Warehouse {suffix}", $"WH-{suffix}", "Main", true);
        context.Warehouses.Add(warehouse);
        return warehouse;
    }

    private static Material AddMaterial(TestDbContext context, string code)
    {
        var material = Material.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), $"مادة {code}", $"Material {code}", code,
            MaterialKind.Consumable, TrackingType.Quantity, false, null);
        context.Materials.Add(material);
        return material;
    }

    private static void AddSetting(
        TestDbContext context,
        Warehouse warehouse,
        Material material,
        decimal minQuantity)
    {
        WarehouseMaterialSetting setting = WarehouseMaterialSetting.Create(
            Guid.NewGuid(), warehouse.Id, material.Id, minQuantity, 999m).Value;
        context.WarehouseMaterialSettings.Add(setting);
    }

    private static InventoryBalance AddBalance(
        TestDbContext context,
        Warehouse warehouse,
        Guid materialId,
        decimal quantity)
    {
        DateTime now = DateTime.UtcNow;
        var balance = InventoryBalance.CreateZero(Guid.NewGuid(), warehouse.Id, materialId, now);
        balance.SetQuantity(quantity, now).IsSuccess.ShouldBeTrue();
        context.InventoryBalances.Add(balance);
        return balance;
    }

    private static GetInventoryBalanceByIdQueryHandler CreateHandler(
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
        return new GetInventoryBalanceByIdQueryHandler(context, userContext, authorization);
    }
}
