using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Domain.Common;
using Domain.Employees;
using Domain.ExternalParties;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.UserRoleScopes;
using Domain.Users;
using Domain.Warehouses;
using Infrastructure.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Authorization;

/// <summary>
/// Cross-organization isolation for the System Setup directories plus the K-1 warehouse OU scope.
/// A Site/Warehouse caller is confined to the organization that owns its bound site: foreign
/// organizations, units, employees, external parties and sites are omitted from lists and yield
/// 404 by id. Runs on the disposable Testcontainers database; the development database is never touched.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class CrossOrganizationIsolationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public CrossOrganizationIsolationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task WarehouseAssignment_OrganizationalUnitScope_IsBoundToWarehouseSite()
    {
        IsolationSeed seed = await SeedAsync(ScopeType.Warehouse);
        AccessTokens tokens = await LoginAsync(seed.Username);
        Authenticate(tokens.AccessToken);

        // Direct service evidence for K-1: a warehouse grant expands to the bound site's units,
        // never an empty set and never another site's units.
        await using AsyncServiceScope authorizationScope = factory.Services.CreateAsyncScope();
        IScopeAuthorizationService authorization = authorizationScope.ServiceProvider
            .GetRequiredService<IScopeAuthorizationService>();
        OrganizationalUnitPermissionScope direct = await authorization.GetOrganizationalUnitPermissionScopeAsync(
            seed.UserId,
            PermissionCodes.OrganizationalUnits.View,
            CancellationToken.None);
        direct.HasEnterpriseAccess.ShouldBeFalse();
        direct.OrganizationalUnitIds.ShouldContain(seed.OwnUnitId);
        direct.OrganizationalUnitIds.ShouldNotContain(seed.ForeignUnitId);

        // HTTP evidence: GET organizational-units returns the bound site's units only.
        IReadOnlyList<UnitItem> units = await ReadPageAsync<UnitItem>(
            await HttpClient.GetAsync("organizational-units"));
        units.Select(item => item.Id).ShouldContain(seed.OwnUnitId);
        units.Select(item => item.Id).ShouldNotContain(seed.ForeignUnitId);
    }

    [Theory]
    [InlineData(ScopeType.Site)]
    [InlineData(ScopeType.Warehouse)]
    public async Task ScopedCaller_CannotReadForeignOrganizationData(ScopeType scopeType)
    {
        IsolationSeed seed = await SeedAsync(scopeType);
        AccessTokens tokens = await LoginAsync(seed.Username);
        Authenticate(tokens.AccessToken);

        // Organizations: own org listed/readable, foreign org omitted and 404 by id.
        IReadOnlyList<OrganizationItem> organizations = await ReadPageAsync<OrganizationItem>(
            await HttpClient.GetAsync("organizations"));
        organizations.Select(item => item.Id).ShouldContain(seed.OwnOrganizationId);
        organizations.Select(item => item.Id).ShouldNotContain(seed.ForeignOrganizationId);
        (await HttpClient.GetAsync($"organizations/{seed.OwnOrganizationId}")).StatusCode
            .ShouldBe(HttpStatusCode.OK);
        (await HttpClient.GetAsync($"organizations/{seed.ForeignOrganizationId}")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);

        // Organizational units: own unit listed, foreign unit omitted and 404 by id.
        IReadOnlyList<UnitItem> units = await ReadPageAsync<UnitItem>(
            await HttpClient.GetAsync("organizational-units"));
        units.Select(item => item.Id).ShouldContain(seed.OwnUnitId);
        units.Select(item => item.Id).ShouldNotContain(seed.ForeignUnitId);
        (await HttpClient.GetAsync($"organizational-units/{seed.ForeignUnitId}")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);

        // Employees: own employee listed, foreign employee omitted and 404 by id. The own-employee
        // assertion also exercises K-1 for Warehouse scope (the list uses the OU permission scope).
        IReadOnlyList<EmployeeItem> employees = await ReadPageAsync<EmployeeItem>(
            await HttpClient.GetAsync("employees"));
        employees.Select(item => item.Id).ShouldContain(seed.OwnEmployeeId);
        employees.Select(item => item.Id).ShouldNotContain(seed.ForeignEmployeeId);
        (await HttpClient.GetAsync($"employees/{seed.ForeignEmployeeId}")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);

        // External parties are Enterprise-only: a scoped caller gets 404 by id.
        (await HttpClient.GetAsync($"external-parties/{seed.ForeignExternalPartyId}")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);

        // Site list is intentionally unscoped; only the by-id read is (D1 added CanAccessSiteAsync).
        (await HttpClient.GetAsync($"sites/{seed.ForeignSiteId}")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);
    }

    private async Task<IsolationSeed> SeedAsync(ScopeType scopeType)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        ApplicationDbContext context = services.GetRequiredService<ApplicationDbContext>();
        IPasswordHasher hasher = services.GetRequiredService<IPasswordHasher>();

        string suffix = Guid.NewGuid().ToString("N")[..10];
        var ownOrganization = Organization.Create(Guid.NewGuid(), $"Own org {suffix}", $"OWN-{suffix}");
        var foreignOrganization = Organization.Create(Guid.NewGuid(), $"Foreign org {suffix}", $"FOR-{suffix}");
        var ownSite = Site.Create(Guid.NewGuid(), ownOrganization.Id, $"Own site {suffix}", $"OS-{suffix}", null);
        var foreignSite = Site.Create(Guid.NewGuid(), foreignOrganization.Id, $"Foreign site {suffix}", $"FS-{suffix}", null);
        var ownUnit = OrganizationalUnit.Create(Guid.NewGuid(), ownSite.Id, null, $"Own unit {suffix}", $"OUO-{suffix}", OrganizationalUnitType.Department);
        var foreignUnit = OrganizationalUnit.Create(Guid.NewGuid(), foreignSite.Id, null, $"Foreign unit {suffix}", $"OUF-{suffix}", OrganizationalUnitType.Department);
        var ownEmployee = Employee.Create(Guid.NewGuid(), ownUnit.Id, $"Own employee {suffix}", $"EPO-{suffix}", "Test", null, "+963931234567");
        var foreignEmployee = Employee.Create(Guid.NewGuid(), foreignUnit.Id, $"Foreign employee {suffix}", $"EPF-{suffix}", "Test", null, "+963931234567");
        var foreignParty = ExternalParty.Create(Guid.NewGuid(), $"طرف {suffix}", $"EXT-{suffix}", null, null);
        var warehouse = Warehouse.Create(Guid.NewGuid(), ownSite.Id, $"Own warehouse {suffix}", $"WH-{suffix}", "Test", true, ownUnit.Id);
        context.AddRange(
            ownOrganization, foreignOrganization, ownSite, foreignSite, ownUnit, foreignUnit,
            ownEmployee, foreignEmployee, foreignParty, warehouse);

        string username = $"iso-{suffix}";
        var user = User.Create(
            Guid.NewGuid(), $"{username}@test.com", username, "Iso", "User",
            hasher.Hash(IntegrationTestWebAppFactory.AdministratorPassword));
        var roleId = Guid.NewGuid();
        var role = Role.Create(roleId, $"Iso role {suffix}", "دور عزل", "Cross-org isolation test role");
        Guid? scopeId = scopeType == ScopeType.Site ? ownSite.Id : warehouse.Id;
        context.AddRange(
            user,
            role,
            RoleAllowedScopeType.Create(roleId, scopeType),
            RolePermission.Create(roleId, WellKnownDottedPermissions.OrganizationViewId),
            UserRoleScope.Create(Guid.NewGuid(), user.Id, roleId, scopeType, scopeId));
        await context.SaveChangesAsync(CancellationToken.None);

        return new IsolationSeed(
            user.Id,
            ownOrganization.Id,
            foreignOrganization.Id,
            ownSite.Id,
            foreignSite.Id,
            ownUnit.Id,
            foreignUnit.Id,
            ownEmployee.Id,
            foreignEmployee.Id,
            foreignParty.Id,
            username);
    }

    private static async Task<IReadOnlyList<T>> ReadPageAsync<T>(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        ApiEnvelope<List<T>>? body = await response.Content.ReadFromJsonAsync<ApiEnvelope<List<T>>>();
        body.ShouldNotBeNull();
        return body.Data;
    }

    private sealed record IsolationSeed(
        Guid UserId,
        Guid OwnOrganizationId,
        Guid ForeignOrganizationId,
        Guid OwnSiteId,
        Guid ForeignSiteId,
        Guid OwnUnitId,
        Guid ForeignUnitId,
        Guid OwnEmployeeId,
        Guid ForeignEmployeeId,
        Guid ForeignExternalPartyId,
        string Username);

    private sealed record OrganizationItem(Guid Id, string Name, string Code, string Status);
    private sealed record UnitItem(Guid Id);
    private sealed record EmployeeItem(Guid Id);
}
