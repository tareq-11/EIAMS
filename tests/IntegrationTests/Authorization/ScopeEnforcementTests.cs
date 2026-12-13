using System.Net;
using System.Net.Http.Json;
using Domain.Common;
using Domain.Employees;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.UserRoleScopes;
using Domain.Users;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Database;
using IntegrationTests.Regression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace IntegrationTests.Authorization;

[Collection(nameof(IntegrationTestCollection))]
public sealed class ScopeEnforcementTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public ScopeEnforcementTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task ProtectedEndpoint_Should_Return401_WhenNotAuthenticated()
    {
        // Act: Call protected endpoint without token
        HttpResponseMessage response = await HttpClient.GetAsync("organizations");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AuditEndpoint_Should_Return403_WhenUserLacksEnterpriseScope()
    {
        // 1. Arrange & Seed
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);

        // Login as Warehouse Keeper (Warehouse scope, not Enterprise)
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);

        // Assign only Warehouse-level role
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await context.UserRoleScopes.Where(assignment => assignment.UserId == userId).ExecuteDeleteAsync();
            var userRole = UserRoleScope.Create(Guid.NewGuid(), userId, WellKnownRoles.WarehouseKeeperId, ScopeType.Warehouse, seed.WarehouseId);
            context.UserRoleScopes.Add(userRole);
            await context.SaveChangesAsync();
        }

        // 2. Act: Try to access Audit Logs endpoint (requires audit-logs:view at Enterprise scope)
        HttpResponseMessage response = await HttpClient.GetAsync($"audit-logs/{Guid.NewGuid()}");

        // 3. Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task WarehouseScopedReadPermissions_Should_AuthorizeMatchingReadEndpointsOnly()
    {
        // Arrange
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        var roleId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        Guid capabilityId;
        Guid destinationCapabilityId;

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var role = Role.Create(roleId, $"Read only {roleId:N}", "دور اختباري", "Warehouse read-only integration role");
            var warehouseGrant = RolePermission.Create(roleId, WellKnownDottedPermissions.WarehouseViewId);
            var inventoryGrant = RolePermission.Create(roleId, WellKnownDottedPermissions.InventoryViewId);
            var allowedScope = RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse);
            var userScope = UserRoleScope.Create(
                Guid.NewGuid(),
                userId,
                roleId,
                ScopeType.Warehouse,
                seed.WarehouseId);
            var document = WarehouseDocument.CreateDraft(
                documentId,
                seed.WarehouseId,
                DocumentType.Receiving,
                $"READ-{Guid.NewGuid():N}"[..20]);

            capabilityId = await context.WarehouseCapabilities
                .Where(item => item.WarehouseId == seed.WarehouseId)
                .Select(item => item.Id)
                .SingleAsync();
            destinationCapabilityId = await context.WarehouseCapabilities
                .Where(item => item.WarehouseId == seed.DestinationWarehouseId)
                .Select(item => item.Id)
                .SingleAsync();

            await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
            context.AddRange(role, allowedScope, warehouseGrant, inventoryGrant, userScope, document);
            await context.SaveChangesAsync();
        }

        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage listResponse = await HttpClient.GetAsync("warehouses");
        HttpResponseMessage byIdResponse = await HttpClient.GetAsync($"warehouses/{seed.WarehouseId}");
        HttpResponseMessage capabilitiesResponse = await HttpClient.GetAsync(
            $"warehouses/{seed.WarehouseId}/capabilities");
        HttpResponseMessage operationsResponse = await HttpClient.GetAsync(
            $"warehouse-capabilities/{capabilityId}/operations");
        HttpResponseMessage settingsResponse = await HttpClient.GetAsync(
            $"warehouses/{seed.WarehouseId}/material-settings");
        HttpResponseMessage balancesResponse = await HttpClient.GetAsync(
            $"warehouses/{seed.WarehouseId}/balances");
        HttpResponseMessage movementsResponse = await HttpClient.GetAsync(
            $"warehouses/{seed.WarehouseId}/stock-movements");
        HttpResponseMessage documentMovementsResponse = await HttpClient.GetAsync(
            $"warehouse-documents/{documentId}/stock-movements");
        HttpResponseMessage inaccessibleWarehouseResponse = await HttpClient.GetAsync(
            $"warehouses/{seed.DestinationWarehouseId}");
        HttpResponseMessage inaccessibleInitializationResponse = await HttpClient.GetAsync(
            $"warehouses/{seed.DestinationWarehouseId}/initialization");
        HttpResponseMessage inaccessibleCapabilitiesResponse = await HttpClient.GetAsync(
            $"warehouses/{seed.DestinationWarehouseId}/capabilities");
        HttpResponseMessage inaccessibleCapabilityOperationsResponse = await HttpClient.GetAsync(
            $"warehouse-capabilities/{destinationCapabilityId}/operations");
        HttpResponseMessage inaccessibleSettingsResponse = await HttpClient.GetAsync(
            $"warehouses/{seed.DestinationWarehouseId}/material-settings");
        HttpResponseMessage inaccessibleBalancesResponse = await HttpClient.GetAsync(
            $"warehouses/{seed.DestinationWarehouseId}/balances");
        HttpResponseMessage inaccessibleWarehouseMovementsResponse = await HttpClient.GetAsync(
            $"warehouses/{seed.DestinationWarehouseId}/stock-movements");
        HttpResponseMessage forbiddenUpdateResponse = await HttpClient.PutAsJsonAsync(
            $"warehouses/{seed.WarehouseId}",
            new
            {
                organizationalUnitId = seed.OrgUnitId,
                name = "Read-only write attempt",
                warehouseType = "Main",
                canHoldStock = true,
                expectedRowVersion = 1
            });
        HttpResponseMessage noPermissionCatalogResponse = await HttpClient.GetAsync("catalog/materials");
        HttpResponseMessage noPermissionSiteResponse = await HttpClient.GetAsync("sites");
        HttpResponseMessage noPermissionUnitResponse = await HttpClient.GetAsync("organizational-units");
        HttpResponseMessage noPermissionSiteDetailResponse = await HttpClient.GetAsync($"sites/{Guid.NewGuid()}");
        HttpResponseMessage noPermissionUnitDetailResponse = await HttpClient.GetAsync($"organizational-units/{Guid.NewGuid()}");

        // Assert
        listResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApiEnvelope<List<WarehouseListItem>>? list =
            await listResponse.Content.ReadFromJsonAsync<ApiEnvelope<List<WarehouseListItem>>>();
        list.ShouldNotBeNull();
        list.Data.Select(item => item.Id).ShouldBe([seed.WarehouseId]);

        byIdResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        capabilitiesResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        operationsResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        settingsResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        balancesResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        movementsResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        documentMovementsResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        inaccessibleWarehouseResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        inaccessibleInitializationResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        inaccessibleCapabilitiesResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        inaccessibleCapabilityOperationsResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        inaccessibleSettingsResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        inaccessibleBalancesResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        inaccessibleWarehouseMovementsResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        forbiddenUpdateResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        noPermissionCatalogResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        noPermissionSiteResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        noPermissionUnitResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        noPermissionSiteDetailResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        noPermissionUnitDetailResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await using AsyncServiceScope verificationScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext verificationContext = verificationScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Warehouse warehouse = await verificationContext.Warehouses.SingleAsync(item => item.Id == seed.WarehouseId);
        warehouse.Name.ShouldNotBe("Read-only write attempt");
        warehouse.RowVersion.ShouldBe(1);
    }

    [Fact]
    public async Task EnterpriseRolesViewPermission_Should_ReadAnotherUsersRoleScopes()
    {
        // Arrange
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        var roleId = Guid.NewGuid();

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var role = Role.Create(roleId, $"Roles reader {roleId:N}", "دور اختباري", "Roles read-only integration role");
            var permission = RolePermission.Create(roleId, WellKnownDottedPermissions.AdminRoleViewId);
            var allowedScope = RoleAllowedScopeType.Create(roleId, ScopeType.Enterprise);
            var userScope = UserRoleScope.Create(
                Guid.NewGuid(),
                userId,
                roleId,
                ScopeType.Enterprise,
                null);
            await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
            context.AddRange(role, allowedScope, permission, userScope);
            await context.SaveChangesAsync();
        }

        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync(
            $"admin/users/{seed.AdminUserId}/role-scope");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WarehouseScopedUser_WithGlobalTreeAndCatalogRead_Should_ReadSharedReferencesOutsideWarehouseScope()
    {
        RegressionSeedData seed = await RegressionTestHelper.SeedAsync(factory.Services);
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        var siteId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var outsideEmployeeId = Guid.NewGuid();

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var roleId = Guid.NewGuid();
            var organization = Organization.Create(Guid.NewGuid(), $"Shared {Guid.NewGuid():N}", $"SH-{Guid.NewGuid():N}"[..12]);
            var site = Site.Create(siteId, organization.Id, $"Shared site {Guid.NewGuid():N}", $"SS-{Guid.NewGuid():N}"[..12], "Other site");
            var unit = OrganizationalUnit.Create(unitId, siteId, null, $"Shared unit {Guid.NewGuid():N}", $"OU-{Guid.NewGuid():N}"[..16], OrganizationalUnitType.Department);
            var outsideEmployee = Employee.Create(outsideEmployeeId, unitId, "Out of scope employee", $"EMP-{Guid.NewGuid():N}"[..12], "Test", null, "+963931234567");
            var role = Role.Create(roleId, $"Reference reader {roleId:N}", "قارئ", "Shared catalog and tree read role");
            context.AddRange(
                organization, site, unit, outsideEmployee, role,
                RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse),
                UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, seed.WarehouseId),
                RolePermission.Create(roleId, WellKnownDottedPermissions.CatalogViewId),
                RolePermission.Create(roleId, WellKnownDottedPermissions.OrganizationViewId));
            await context.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
            await context.SaveChangesAsync();
        }

        Authenticate(tokens.AccessToken);

        (await HttpClient.GetAsync("catalog/materials")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.GetAsync($"catalog/materials/{seed.NormalMaterialId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.GetAsync("catalog/domains")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.GetAsync("catalog/categories")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.GetAsync("catalog/families")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.GetAsync("catalog/units-of-measure")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HttpClient.GetAsync("organizations")).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage sitesResponse = await HttpClient.GetAsync("sites");
        sitesResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApiEnvelope<List<SiteListItem>>? sites = await sitesResponse.Content.ReadFromJsonAsync<ApiEnvelope<List<SiteListItem>>>();
        sites.ShouldNotBeNull();
        // T-01B: GET /sites is scope-enforced like the by-id read. A warehouse-scoped caller
        // sees only the site bound to its warehouse, so the out-of-scope site is absent.
        sites.Data.Select(item => item.Id).ShouldNotContain(siteId);
        (await HttpClient.GetAsync($"sites/{siteId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        HttpResponseMessage unitsResponse = await HttpClient.GetAsync("organizational-units");
        unitsResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApiEnvelope<List<UnitListItem>>? units = await unitsResponse.Content.ReadFromJsonAsync<ApiEnvelope<List<UnitListItem>>>();
        units.ShouldNotBeNull();
        units.Data.Select(item => item.Id).ShouldNotContain(unitId);
        (await HttpClient.GetAsync($"organizational-units/{unitId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        HttpResponseMessage employeesResponse = await HttpClient.GetAsync("employees");
        employeesResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApiEnvelope<List<EmployeeListItem>>? employees = await employeesResponse.Content.ReadFromJsonAsync<ApiEnvelope<List<EmployeeListItem>>>();
        employees.ShouldNotBeNull();
        employees.Data.Select(item => item.Id).ShouldNotContain(outsideEmployeeId);
        (await HttpClient.GetAsync("audit-logs")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private sealed record WarehouseListItem(Guid Id);
    private sealed record SiteListItem(Guid Id);
    private sealed record UnitListItem(Guid Id);
    private sealed record EmployeeListItem(Guid Id);
}
