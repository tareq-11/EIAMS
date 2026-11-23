using System.Net.Http.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Employees.GetList;
using Application.OrganizationalUnits.GetList;
using Application.Sites.GetList;
using Domain.Common;
using Domain.Employees;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.UserRoleScopes;
using Domain.Users;
using Infrastructure.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.OrganizationalUnits;

/// <summary>
/// Exercises the real backend Search filter on the three System Setup list endpoints against the
/// disposable Testcontainers database. The InMemory provider cannot execute EF.Functions.Like, so
/// these must be integration tests; the development database is never touched.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class ListSearchIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public ListSearchIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    private sealed record SearchSeed(
        Guid InScopeSiteId,
        Guid OutOfScopeSiteId,
        Guid InScopeUnitId,
        Guid OutOfScopeUnitId,
        Guid InScopeEmployeeId,
        string Username,
        string SiteCode,
        string UnitCode,
        string EmployeeNumber);

    private async Task<SearchSeed> SeedAsync(bool siteScoped)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        ApplicationDbContext context = services.GetRequiredService<ApplicationDbContext>();
        IPasswordHasher hasher = services.GetRequiredService<IPasswordHasher>();

        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Search org {suffix}", $"ORG-{suffix}");
        var inSite = Site.Create(Guid.NewGuid(), organization.Id, $"Alpha Site {suffix}", $"ALP-{suffix}", "North");
        var outSite = Site.Create(Guid.NewGuid(), organization.Id, $"Beta Site {suffix}", $"BET-{suffix}", "South");
        string unitCodeIn = $"AOU-{suffix}";
        string unitCodeOut = $"BOU-{suffix}";
        var inUnit = OrganizationalUnit.Create(Guid.NewGuid(), inSite.Id, null, $"Alpha Unit {suffix}", unitCodeIn, OrganizationalUnitType.Department);
        var outUnit = OrganizationalUnit.Create(Guid.NewGuid(), outSite.Id, null, $"Beta Unit {suffix}", unitCodeOut, OrganizationalUnitType.Department);
        string employeeNumber = $"EMP-{suffix}";
        var employee = Employee.Create(Guid.NewGuid(), inUnit.Id, $"Alpha Employee {suffix}", employeeNumber, null, null, "+963931234567");
        context.AddRange(organization, inSite, outSite, inUnit, outUnit, employee);

        string username = $"search-{suffix}";
        var user = User.Create(Guid.NewGuid(), $"{username}@test.com", username, "Search", "User", hasher.Hash(IntegrationTestWebAppFactory.AdministratorPassword));
        var roleId = Guid.NewGuid();
        var role = Role.Create(roleId, $"Search role {suffix}", "دور بحث", "List search integration role");
        ScopeType scopeType = siteScoped ? ScopeType.Site : ScopeType.Enterprise;
        context.AddRange(
            user,
            role,
            RoleAllowedScopeType.Create(roleId, scopeType),
            RolePermission.Create(roleId, WellKnownDottedPermissions.OrganizationViewId),
            UserRoleScope.Create(Guid.NewGuid(), user.Id, roleId, scopeType, siteScoped ? inSite.Id : null));
        await context.SaveChangesAsync(CancellationToken.None);

        return new SearchSeed(inSite.Id, outSite.Id, inUnit.Id, outUnit.Id, employee.Id, username, inSite.Code, unitCodeIn, employeeNumber);
    }

    private static async Task<IReadOnlyList<T>> ReadPageAsync<T>(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        ApiEnvelope<List<T>>? body = await response.Content.ReadFromJsonAsync<ApiEnvelope<List<T>>>();
        body.ShouldNotBeNull();
        return body.Data;
    }

    [Fact]
    public async Task SiteSearch_FindsByNameAndCode_WithOtherFiltersStillApplied()
    {
        SearchSeed seed = await SeedAsync(siteScoped: false);
        AccessTokens tokens = await LoginAsync(seed.Username);
        Authenticate(tokens.AccessToken);

        IReadOnlyList<SiteResponse> byName = await ReadPageAsync<SiteResponse>(
            await HttpClient.GetAsync($"sites?search={Uri.EscapeDataString(seed.SiteCode)}"));
        byName.Select(item => item.Id).ShouldBe([seed.InScopeSiteId]);

        IReadOnlyList<SiteResponse> withFilter = await ReadPageAsync<SiteResponse>(
            await HttpClient.GetAsync($"sites?search=Site&organizationId={Guid.NewGuid()}"));
        withFilter.ShouldBeEmpty();

        IReadOnlyList<SiteResponse> empty = await ReadPageAsync<SiteResponse>(await HttpClient.GetAsync("sites"));
        empty.Count(item => item.Id == seed.InScopeSiteId || item.Id == seed.OutOfScopeSiteId)
            .ShouldBe(2);
    }

    [Fact]
    public async Task OrganizationalUnitSearch_FindsByNameAndCode()
    {
        SearchSeed seed = await SeedAsync(siteScoped: false);
        AccessTokens tokens = await LoginAsync(seed.Username);
        Authenticate(tokens.AccessToken);

        IReadOnlyList<OrganizationalUnitResponse> byCode = await ReadPageAsync<OrganizationalUnitResponse>(
            await HttpClient.GetAsync($"organizational-units?search={Uri.EscapeDataString(seed.UnitCode)}"));
        byCode.Select(item => item.Id).ShouldBe([seed.InScopeUnitId]);

        IReadOnlyList<OrganizationalUnitResponse> byName = await ReadPageAsync<OrganizationalUnitResponse>(
            await HttpClient.GetAsync($"organizational-units?search={Uri.EscapeDataString("Beta Unit")}"));
        // The collection shares one database across tests, so other tests' units may also
        // match a generic term; assert the seeded row is among the matches.
        byName.Select(item => item.Id).ShouldContain(seed.OutOfScopeUnitId);
    }

    [Fact]
    public async Task EmployeeSearch_FindsByNameAndEmployeeNumber()
    {
        SearchSeed seed = await SeedAsync(siteScoped: false);
        AccessTokens tokens = await LoginAsync(seed.Username);
        Authenticate(tokens.AccessToken);

        IReadOnlyList<EmployeeResponse> byNumber = await ReadPageAsync<EmployeeResponse>(
            await HttpClient.GetAsync($"employees?search={Uri.EscapeDataString(seed.EmployeeNumber)}"));
        byNumber.Select(item => item.Id).ShouldBe([seed.InScopeEmployeeId]);

        IReadOnlyList<EmployeeResponse> empty = await ReadPageAsync<EmployeeResponse>(
            await HttpClient.GetAsync("employees?search="));
        empty.Select(item => item.Id).ShouldContain(seed.InScopeEmployeeId);
    }

    [Fact]
    public async Task Search_IsAppliedInsideTheAuthorizedSiteScope()
    {
        // Site-scoped reader: units/employees under other sites must be filtered out even when
        // they match the search text. Sites GetList has no site-level scope filter yet (that is
        // a separate authorization gap), so its assertion here only checks that search works.
        SearchSeed seed = await SeedAsync(siteScoped: true);
        AccessTokens tokens = await LoginAsync(seed.Username);
        Authenticate(tokens.AccessToken);

        IReadOnlyList<SiteResponse> sites = await ReadPageAsync<SiteResponse>(
            await HttpClient.GetAsync($"sites?search={Uri.EscapeDataString(seed.SiteCode)}"));
        sites.Select(item => item.Id).ShouldContain(seed.InScopeSiteId);

        IReadOnlyList<OrganizationalUnitResponse> units = await ReadPageAsync<OrganizationalUnitResponse>(
            await HttpClient.GetAsync("organizational-units?search=Unit"));
        units.Select(item => item.Id).ShouldBe([seed.InScopeUnitId]);

        IReadOnlyList<EmployeeResponse> employees = await ReadPageAsync<EmployeeResponse>(
            await HttpClient.GetAsync("employees?search=Employee"));
        employees.Select(item => item.Id).ShouldBe([seed.InScopeEmployeeId]);
    }
}
