using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Pagination;
using Application.UnitTests.Abstractions;
using Application.WarehouseMaterialSettings.GetByWarehouse;
using Domain.Common;
using Domain.Materials;
using Domain.WarehouseMaterialSettings;
using Domain.Warehouses;
using SharedKernel;

namespace Application.UnitTests.WarehouseMaterialSettings;

public sealed class GetWarehouseMaterialSettingsQueryHandlerTests : BaseHandlerTest
{
    [Fact]
    public async Task Handle_ShouldReturnAllSettings_WhenUnfiltered()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid warehouseId, Guid activeSettingId, Guid inactiveSettingId, _) = await SeedAsync(context);
        GetWarehouseMaterialSettingsQueryHandler handler = CreateHandler(context);

        Result<PagedResult<WarehouseMaterialSettingResponse>> result = await handler.Handle(
            new GetWarehouseMaterialSettingsQuery(warehouseId, 1, 20), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.TotalItems.ShouldBe(2);
        result.Value.Items.Select(item => item.Id).ShouldContain(activeSettingId);
        result.Value.Items.Select(item => item.Id).ShouldContain(inactiveSettingId);
    }

    [Fact]
    public async Task Handle_ShouldFilterByMaterialNameAndCode_WhenSearchSupplied()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid warehouseId, Guid activeSettingId, Guid inactiveSettingId, _) = await SeedAsync(context);
        GetWarehouseMaterialSettingsQueryHandler handler = CreateHandler(context);

        // By code (case-insensitive upper-normalized, as in GetMaterials).
        Result<PagedResult<WarehouseMaterialSettingResponse>> byCode = await handler.Handle(
            new GetWarehouseMaterialSettingsQuery(warehouseId, 1, 20, Search: "alpha"),
            CancellationToken.None);
        // By Arabic name text.
        Result<PagedResult<WarehouseMaterialSettingResponse>> byName = await handler.Handle(
            new GetWarehouseMaterialSettingsQuery(warehouseId, 1, 20, Search: "برتقال"),
            CancellationToken.None);

        byCode.IsSuccess.ShouldBeTrue();
        byCode.Value.TotalItems.ShouldBe(1);
        byCode.Value.Items[0].Id.ShouldBe(inactiveSettingId);
        byName.IsSuccess.ShouldBeTrue();
        byName.Value.TotalItems.ShouldBe(1);
        byName.Value.Items[0].Id.ShouldBe(activeSettingId);
    }

    [Fact]
    public async Task Handle_ShouldFilterBySettingActiveFlag_WhenIsActiveSupplied()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid warehouseId, Guid activeSettingId, Guid inactiveSettingId, _) = await SeedAsync(context);
        GetWarehouseMaterialSettingsQueryHandler handler = CreateHandler(context);

        Result<PagedResult<WarehouseMaterialSettingResponse>> active = await handler.Handle(
            new GetWarehouseMaterialSettingsQuery(warehouseId, 1, 20, IsActive: true),
            CancellationToken.None);
        Result<PagedResult<WarehouseMaterialSettingResponse>> inactive = await handler.Handle(
            new GetWarehouseMaterialSettingsQuery(warehouseId, 1, 20, IsActive: false),
            CancellationToken.None);

        active.IsSuccess.ShouldBeTrue();
        active.Value.TotalItems.ShouldBe(1);
        active.Value.Items[0].Id.ShouldBe(activeSettingId);
        inactive.IsSuccess.ShouldBeTrue();
        inactive.Value.TotalItems.ShouldBe(1);
        inactive.Value.Items[0].Id.ShouldBe(inactiveSettingId);
    }

    [Fact]
    public async Task Handle_ShouldCombineSearchAndIsActiveFilters()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid warehouseId, Guid activeSettingId, _, _) = await SeedAsync(context);
        GetWarehouseMaterialSettingsQueryHandler handler = CreateHandler(context);

        // "مادة" matches both materials by name; IsActive narrows to the Active setting
        // (whose material is Inactive - proving IsActive reads the setting, not the material).
        Result<PagedResult<WarehouseMaterialSettingResponse>> result = await handler.Handle(
            new GetWarehouseMaterialSettingsQuery(warehouseId, 1, 20, Search: "مادة", IsActive: true),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.TotalItems.ShouldBe(1);
        result.Value.Items[0].Id.ShouldBe(activeSettingId);
    }

    private static async Task<(Guid WarehouseId, Guid ActiveSettingId, Guid InactiveSettingId, Guid Unused)> SeedAsync(
        TestDbContext context)
    {
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Main Warehouse", "WH-MAIN", "Main", true);
        context.Warehouses.Add(warehouse);

        Material activeMaterial = CreateMaterial("اعتماد مادة", "ALPHA-001", MaterialStatus.Active);
        Material inactiveMaterial = CreateMaterial("برتقال مادة", "OMEGA-002", MaterialStatus.Inactive);
        context.Materials.Add(activeMaterial);
        context.Materials.Add(inactiveMaterial);

        // Discriminator seeds: material status and setting status deliberately disagree, so the
        // IsActive tests prove which entity the filter reads.
        // (i) Active material + Inactive setting.
        WarehouseMaterialSetting inactiveSetting = AddSetting(context, warehouse.Id, activeMaterial.Id);
        inactiveSetting.SetStatus(Status.Inactive);
        // (ii) Inactive material + Active setting (the Create default).
        WarehouseMaterialSetting activeSetting = AddSetting(context, warehouse.Id, inactiveMaterial.Id);
        await context.SaveChangesAsync();
        return (warehouse.Id, activeSetting.Id, inactiveSetting.Id, Guid.Empty);
    }

    private static Material CreateMaterial(string nameAr, string code, MaterialStatus status)
    {
        var material = Material.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), nameAr, null, code,
            MaterialKind.Consumable, TrackingType.Quantity, false, null);
        material.SetStatus(status).IsSuccess.ShouldBeTrue();
        return material;
    }

    private static WarehouseMaterialSetting AddSetting(TestDbContext context, Guid warehouseId, Guid materialId)
    {
        WarehouseMaterialSetting setting = WarehouseMaterialSetting.Create(
            Guid.NewGuid(), warehouseId, materialId, 1m, 10m).Value;
        context.WarehouseMaterialSettings.Add(setting);
        return setting;
    }

    private static GetWarehouseMaterialSettingsQueryHandler CreateHandler(TestDbContext context)
    {
        var userId = Guid.NewGuid();
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(userId);
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionInScopeAsync(
                userId,
                PermissionCodes.Warehouses.View,
                ScopeType.Warehouse,
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(true);
        return new GetWarehouseMaterialSettingsQueryHandler(context, userContext, authorization);
    }
}
