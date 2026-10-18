using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Common;
using Domain.InventoryCounts;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.Organizations;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.UnitsOfMeasure;
using Domain.UserRoleScopes;
using Domain.WarehouseCapabilities;
using Domain.WarehouseCapabilityOperations;
using Domain.Warehouses;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.M7;

/// <summary>
/// G-5 / B2: in v1 only <c>SoftFreeze</c> may be planned. <c>HardFreeze</c> and <c>NoFreeze</c>
/// stay in the enum (the <c>ck_inventory_counts_freeze_valid</c> check constraint lists all three)
/// but POST /inventory-counts must reject them with the stable dotted code
/// <c>InventoryCounts.FreezePolicyNotSupportedInV1</c> and an Arabic message, without writing a
/// count row.
/// </summary>
public sealed class FreezePolicyV1GuardApiTests : BaseIntegrationTest
{
    private const string FreezePolicyNotSupportedCode = "InventoryCounts.FreezePolicyNotSupportedInV1";
    private readonly IntegrationTestWebAppFactory factory;

    public FreezePolicyV1GuardApiTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Theory]
    [InlineData("HardFreeze")]
    [InlineData("NoFreeze")]
    public async Task Plan_ShouldRejectFreezePoliciesNotCreatableInV1(string freezePolicy)
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Surprise",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        JsonElement error = body.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe("VALIDATION_GENERAL");
        JsonElement failures = error.GetProperty("details").GetProperty("errors");
        failures.ValueKind.ShouldBe(JsonValueKind.Array);
        JsonElement[] freezeFailures = failures.EnumerateArray()
            .Where(failure => failure.GetProperty("code").GetString() == FreezePolicyNotSupportedCode)
            .ToArray();
        freezeFailures.ShouldHaveSingleItem();
        // The machine-readable code is stable and the message is Arabic.
        freezeFailures[0].GetProperty("description").GetString()!.ShouldContain("SoftFreeze");

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.InventoryCounts.CountAsync(count => count.WarehouseId == seed.WarehouseId)).ShouldBe(0);
    }

    [Fact]
    public async Task Plan_ShouldAcceptSoftFreeze()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        FreezeSeed seed = await SeedAsync();
        await GrantPlanPermissionAsync(userId, seed.WarehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("inventory-counts", new
        {
            warehouseId = seed.WarehouseId,
            countType = "Surprise",
            scopeType = "SelectedMaterials",
            materialIds = new[] { seed.MaterialId },
            freezePolicy = "SoftFreeze"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Guid countId = body.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        InventoryCount count = await context.InventoryCounts.SingleAsync(item => item.Id == countId);
        count.FreezePolicy.ShouldBe(Domain.Common.FreezePolicy.SoftFreeze);
    }

    private async Task<FreezeSeed> SeedAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Freeze org {suffix}", $"FO{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Freeze site {suffix}", $"FS{suffix}", null);
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Freeze warehouse {suffix}", $"FW{suffix}", "Main", true);
        var unit = UnitOfMeasure.Create(Guid.NewGuid(), $"Freeze unit {suffix}", $"FU{suffix}", "Count");
        var domain = MaterialDomain.Create(Guid.NewGuid(), $"Freeze domain {suffix}", $"FD{suffix}");
        var category = MaterialCategory.Create(
            Guid.NewGuid(), domain.Id, null, $"Freeze category {suffix}", $"FC{suffix}");
        var family = MaterialFamily.Create(
            Guid.NewGuid(), category.Id, $"Freeze family {suffix}", $"FF{suffix}");
        var material = Material.Create(
            Guid.NewGuid(), family.Id, unit.Id, $"Freeze material {suffix}", null, $"FM{suffix}",
            MaterialKind.Consumable, TrackingType.Quantity, false, null);
        var capability = WarehouseCapability.Create(Guid.NewGuid(), warehouse.Id, domain.Id);
        context.AddRange(organization, site, warehouse, unit, domain, category, family, material, capability,
            WarehouseCapabilityOperation.Create(Guid.NewGuid(), capability.Id, OperationType.Count));
        await context.SaveChangesAsync();
        return new FreezeSeed(warehouse.Id, material.Id);
    }

    private async Task GrantPlanPermissionAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"Freeze planner {roleId:N}", "دور اختباري", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.CountPlanId));
        await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private sealed record FreezeSeed(Guid WarehouseId, Guid MaterialId);
}
