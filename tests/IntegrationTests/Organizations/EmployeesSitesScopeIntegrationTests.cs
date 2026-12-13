using System.Net;
using System.Text.Json;
using Application.Abstractions.Authentication;
using Domain.Common;
using Domain.Employees;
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

namespace IntegrationTests.Organizations;

/// <summary>
/// Server-owned filtering, sorting and scope enforcement for GET /employees and GET /sites.
/// Runs against the disposable PostgreSQL 17 Testcontainers database; the development database is
/// never touched. Every assertion uses ids from this test's own fixture because the collection
/// shares one database across tests.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class EmployeesSitesScopeIntegrationTests : BaseIntegrationTest
{
    private static readonly JsonSerializerOptions WireJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IntegrationTestWebAppFactory factory;

    public EmployeesSitesScopeIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task EnterpriseCaller_SiteIdFilter_ReturnsEmployeesOfThatSiteOnly()
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(seed.EnterpriseUsername);

        IReadOnlyList<EmployeeItem> inSite = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?siteId={seed.OwnSiteId}&pageSize=100"));
        IReadOnlyList<EmployeeItem> siblingSite = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?siteId={seed.SiblingSiteId}&pageSize=100"));
        IReadOnlyList<EmployeeItem> foreignSite = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?siteId={seed.ForeignSiteId}&pageSize=100"));

        inSite.Select(item => item.Id).OrderBy(id => id).ShouldBe(seed.OwnEmployeeIds.OrderBy(id => id));
        siblingSite.Select(item => item.Id).ShouldBe([seed.SiblingEmployeeId]);
        foreignSite.Select(item => item.Id).ShouldBe([seed.ForeignEmployeeId]);
    }

    [Fact]
    public async Task EnterpriseCaller_SiteIdAndOrgUnitId_AreIntersected()
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(seed.EnterpriseUsername);

        IReadOnlyList<EmployeeItem> matching = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?siteId={seed.OwnSiteId}&orgUnitId={seed.OwnUnitId}"));
        IReadOnlyList<EmployeeItem> conflicting = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?siteId={seed.OwnSiteId}&orgUnitId={seed.SiblingUnitId}"));

        matching.Select(item => item.Id).OrderBy(id => id).ShouldBe(seed.OwnEmployeeIds.OrderBy(id => id));
        conflicting.ShouldBeEmpty();
    }

    [Fact]
    public async Task EnterpriseCaller_SearchStatusAndSiteId_AreIntersected()
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(seed.EnterpriseUsername);

        IReadOnlyList<EmployeeItem> matching = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync(
                $"employees?siteId={seed.OwnSiteId}&status=Active&search={Uri.EscapeDataString(seed.ActiveEmployeeNumber)}"));
        IReadOnlyList<EmployeeItem> wrongStatus = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync(
                $"employees?siteId={seed.OwnSiteId}&status=Inactive&search={Uri.EscapeDataString(seed.ActiveEmployeeNumber)}"));
        IReadOnlyList<EmployeeItem> wrongSite = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync(
                $"employees?siteId={seed.ForeignSiteId}&status=Active&search={Uri.EscapeDataString(seed.ActiveEmployeeNumber)}"));

        matching.Select(item => item.Id).ShouldBe([seed.ActiveEmployeeId]);
        wrongStatus.ShouldBeEmpty();
        wrongSite.ShouldBeEmpty();
    }

    [Fact]
    public async Task EmployeeSort_IsAscendingByDefault_AndSupportsDescendingBeforePagination()
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(seed.EnterpriseUsername);

        string filter = $"siteId={seed.OwnSiteId}&status=Active&pageSize=2";
        IReadOnlyList<EmployeeItem> defaultFirst = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?{filter}&page=1"));
        (IReadOnlyList<EmployeeItem> ascFirst, JsonElement ascMeta) = await ReadPageAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?{filter}&page=1&sortBy=FullName&sortDirection=Ascending"));
        (IReadOnlyList<EmployeeItem> ascSecond, _) = await ReadPageAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?{filter}&page=2&sortBy=FullName&sortDirection=Ascending"));
        (IReadOnlyList<EmployeeItem> descFirst, JsonElement descMeta) = await ReadPageAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?{filter}&page=1&sortBy=FullName&sortDirection=Descending"));
        (IReadOnlyList<EmployeeItem> descSecond, _) = await ReadPageAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?{filter}&page=2&sortBy=FullName&sortDirection=Descending"));

        defaultFirst.Select(item => item.FullName).ShouldBe(ascFirst.Select(item => item.FullName));
        // Only the three Active employees of this fixture's site are in the sorted page set.
        ascMeta.GetProperty("total_count").GetInt32().ShouldBe(3);
        ascMeta.GetProperty("total_pages").GetInt32().ShouldBe(2);
        ascMeta.GetProperty("has_next_page").GetBoolean().ShouldBeTrue();
        ascFirst.Select(item => item.FullName).ShouldBe([seed.FirstName, seed.MiddleName]);
        ascSecond.Select(item => item.FullName).ShouldBe([seed.LastName]);
        descMeta.GetProperty("total_count").GetInt32().ShouldBe(3);
        descFirst.Select(item => item.FullName).ShouldBe([seed.LastName, seed.MiddleName]);
        descSecond.Select(item => item.FullName).ShouldBe([seed.FirstName]);
    }

    [Theory]
    [InlineData("sortBy=NotAField")]
    // An ordinal binds successfully through MVC's lenient enum binder (or maps to FullName when it
    // is zero), so the controller's exact-name guard rejects it before the handler runs.
    [InlineData("sortBy=5")]
    [InlineData("sortDirection=sideways")]
    public async Task EmployeeSort_RejectsValuesOutsideTheAllowlist(string invalidParameter)
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(seed.EnterpriseUsername);

        using HttpResponseMessage response =
            await HttpClient.GetAsync($"employees?siteId={seed.OwnSiteId}&{invalidParameter}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task EmployeeSort_OrdinalIsRejectedWithInvalidSortByCode()
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(seed.EnterpriseUsername);

        using HttpResponseMessage response =
            await HttpClient.GetAsync($"employees?siteId={seed.OwnSiteId}&sortBy=0");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("error").GetProperty("code").GetString()
            .ShouldBe("EMPLOYEES_INVALID_SORT_BY");
    }

    [Fact]
    public async Task SiteScopedCaller_SeesOnlyBoundSite_AndCannotExpandWithFilters()
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(seed.SiteUsername);

        IReadOnlyList<SiteItem> all = await ReadItemsAsync<SiteItem>(await HttpClient.GetAsync("sites?pageSize=100"));
        IReadOnlyList<SiteItem> foreignOrg = await ReadItemsAsync<SiteItem>(
            await HttpClient.GetAsync($"sites?organizationId={seed.ForeignOrgId}&pageSize=100"));
        IReadOnlyList<SiteItem> foreignSearch = await ReadItemsAsync<SiteItem>(
            await HttpClient.GetAsync($"sites?search={Uri.EscapeDataString(seed.ForeignSiteCode)}"));
        IReadOnlyList<SiteItem> ownFiltered = await ReadItemsAsync<SiteItem>(
            await HttpClient.GetAsync($"sites?organizationId={seed.OwnOrgId}&status=Active&search={Uri.EscapeDataString(seed.OwnSiteCode)}"));

        all.Select(item => item.Id).ShouldBe([seed.OwnSiteId]);
        foreignOrg.ShouldBeEmpty();
        foreignSearch.ShouldBeEmpty();
        ownFiltered.Select(item => item.Id).ShouldBe([seed.OwnSiteId]);
    }

    [Fact]
    public async Task WarehouseScopedCaller_SeesOnlyTheWarehouseBoundSite()
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(seed.WarehouseUsername);

        IReadOnlyList<SiteItem> all = await ReadItemsAsync<SiteItem>(await HttpClient.GetAsync("sites?pageSize=100"));
        IReadOnlyList<SiteItem> sibling = await ReadItemsAsync<SiteItem>(
            await HttpClient.GetAsync($"sites?organizationId={seed.OwnOrgId}&pageSize=100"));
        IReadOnlyList<SiteItem> byId = await ReadItemsAsync<SiteItem>(
            await HttpClient.GetAsync($"sites?search={Uri.EscapeDataString(seed.SiblingSiteCode)}"));

        all.Select(item => item.Id).ShouldBe([seed.OwnSiteId]);
        sibling.Select(item => item.Id).ShouldBe([seed.OwnSiteId]);
        byId.ShouldBeEmpty();
        (await HttpClient.GetAsync($"sites/{seed.ForeignSiteId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await HttpClient.GetAsync($"sites/{seed.OwnSiteId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task EnterpriseCaller_WithOrganizationFilter_DoesNotSeeOtherOrganizationsSites()
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(seed.EnterpriseUsername);

        IReadOnlyList<SiteItem> ownOrg = await ReadItemsAsync<SiteItem>(
            await HttpClient.GetAsync($"sites?organizationId={seed.OwnOrgId}&pageSize=100"));
        IReadOnlyList<SiteItem> foreignOrg = await ReadItemsAsync<SiteItem>(
            await HttpClient.GetAsync($"sites?organizationId={seed.ForeignOrgId}&pageSize=100"));

        ownOrg.Select(item => item.Id).ShouldContain(seed.OwnSiteId);
        ownOrg.Select(item => item.Id).ShouldContain(seed.SiblingSiteId);
        ownOrg.Select(item => item.Id).ShouldNotContain(seed.ForeignSiteId);
        foreignOrg.Select(item => item.Id).ShouldBe([seed.ForeignSiteId]);
    }

    [Theory]
    [InlineData("site")]
    [InlineData("warehouse")]
    public async Task ScopedCaller_EmployeeSiteIdFilter_CannotReachAnotherSite(string scope)
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(scope == "site" ? seed.SiteUsername : seed.WarehouseUsername);

        IReadOnlyList<EmployeeItem> own = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?siteId={seed.OwnSiteId}&pageSize=100"));
        IReadOnlyList<EmployeeItem> sibling = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?siteId={seed.SiblingSiteId}&pageSize=100"));
        IReadOnlyList<EmployeeItem> foreign = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync($"employees?siteId={seed.ForeignSiteId}&pageSize=100"));
        IReadOnlyList<EmployeeItem> unfiltered = await ReadItemsAsync<EmployeeItem>(
            await HttpClient.GetAsync("employees?pageSize=100"));

        own.Select(item => item.Id).OrderBy(id => id).ShouldBe(seed.OwnEmployeeIds.OrderBy(id => id));
        sibling.ShouldBeEmpty();
        foreign.ShouldBeEmpty();
        unfiltered.Select(item => item.Id).OrderBy(id => id).ShouldBe(seed.OwnEmployeeIds.OrderBy(id => id));
    }

    [Fact]
    public async Task OrganizationalUnitList_IsScopedAndUsesServerSearchAndPagination()
    {
        Fixture seed = await SeedAsync();
        await LoginAsAsync(seed.SiteUsername);

        IReadOnlyList<UnitItem> own = await ReadItemsAsync<UnitItem>(
            await HttpClient.GetAsync($"organizational-units?search={Uri.EscapeDataString(seed.OwnUnitCode)}"));
        IReadOnlyList<UnitItem> sibling = await ReadItemsAsync<UnitItem>(
            await HttpClient.GetAsync($"organizational-units?search={Uri.EscapeDataString(seed.SiblingUnitCode)}"));
        (IReadOnlyList<UnitItem> firstPage, JsonElement meta) = await ReadPageAsync<UnitItem>(
            await HttpClient.GetAsync("organizational-units?page=1&pageSize=1"));

        own.Select(item => item.Id).ShouldBe([seed.OwnUnitId]);
        sibling.ShouldBeEmpty();
        firstPage.Count.ShouldBe(1);
        meta.GetProperty("page_size").GetInt32().ShouldBe(1);
        meta.GetProperty("total_count").GetInt32().ShouldBe(1);
    }

    private async Task LoginAsAsync(string username)
    {
        AccessTokens tokens = await LoginAsync(username);
        Authenticate(tokens.AccessToken);
    }

    private static async Task<IReadOnlyList<T>> ReadItemsAsync<T>(HttpResponseMessage response)
    {
        (IReadOnlyList<T> items, _) = await ReadPageAsync<T>(response);
        return items;
    }

    private static async Task<(IReadOnlyList<T> Items, JsonElement Pagination)> ReadPageAsync<T>(
        HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement root = document.RootElement;
        List<T> items = root.GetProperty("data").Deserialize<List<T>>(WireJsonOptions)!;
        return (items, root.GetProperty("pagination").Clone());
    }

    private async Task<Fixture> SeedAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        ApplicationDbContext context = services.GetRequiredService<ApplicationDbContext>();
        IPasswordHasher hasher = services.GetRequiredService<IPasswordHasher>();

        string suffix = Guid.NewGuid().ToString("N")[..10];
        var ownOrg = Organization.Create(Guid.NewGuid(), $"Own org {suffix}", $"OWNO-{suffix}");
        var foreignOrg = Organization.Create(Guid.NewGuid(), $"Foreign org {suffix}", $"FORO-{suffix}");
        var ownSite = Site.Create(Guid.NewGuid(), ownOrg.Id, $"Own site {suffix}", $"OWNS-{suffix}", "North");
        var siblingSite = Site.Create(Guid.NewGuid(), ownOrg.Id, $"Sibling site {suffix}", $"SIBS-{suffix}", "South");
        var foreignSite = Site.Create(Guid.NewGuid(), foreignOrg.Id, $"Foreign site {suffix}", $"FORS-{suffix}", "East");
        var ownUnit = OrganizationalUnit.Create(Guid.NewGuid(), ownSite.Id, null, $"Own unit {suffix}", $"OWNU-{suffix}", OrganizationalUnitType.Department);
        var siblingUnit = OrganizationalUnit.Create(Guid.NewGuid(), siblingSite.Id, null, $"Sibling unit {suffix}", $"SIBU-{suffix}", OrganizationalUnitType.Department);
        var foreignUnit = OrganizationalUnit.Create(Guid.NewGuid(), foreignSite.Id, null, $"Foreign unit {suffix}", $"FORU-{suffix}", OrganizationalUnitType.Department);

        string employeeNumber = $"EMP-{suffix}";
        string firstName = $"AAA {suffix}";
        string middleName = $"MMM {suffix}";
        string lastName = $"ZZZ {suffix}";
        var first = Employee.Create(Guid.NewGuid(), ownUnit.Id, firstName, $"{employeeNumber}-1", null, null, "+963931234567");
        var middle = Employee.Create(Guid.NewGuid(), ownUnit.Id, middleName, $"{employeeNumber}-2", null, null, "+963931234568");
        var last = Employee.Create(Guid.NewGuid(), ownUnit.Id, lastName, $"{employeeNumber}-3", null, null, "+963931234569");
        var inactive = Employee.Create(Guid.NewGuid(), ownUnit.Id, $"SSS {suffix}", $"{employeeNumber}-4", null, null, "+963931234570");
        inactive.SetStatus(Status.Inactive);
        var siblingEmployee = Employee.Create(Guid.NewGuid(), siblingUnit.Id, $"Sibling {suffix}", $"{employeeNumber}-5", null, null, "+963931234571");
        var foreignEmployee = Employee.Create(Guid.NewGuid(), foreignUnit.Id, $"Foreign {suffix}", $"{employeeNumber}-6", null, null, "+963931234572");

        var warehouse = Warehouse.Create(Guid.NewGuid(), ownSite.Id, $"Own warehouse {suffix}", $"WH-{suffix}", "Test", true, ownUnit.Id);
        context.AddRange(
            ownOrg, foreignOrg, ownSite, siblingSite, foreignSite, ownUnit, siblingUnit, foreignUnit,
            first, middle, last, inactive, siblingEmployee, foreignEmployee, warehouse);

        string enterpriseUsername = $"ent-{suffix}";
        string siteUsername = $"site-{suffix}";
        string warehouseUsername = $"wh-{suffix}";
        Guid enterpriseUserId = AddUser(enterpriseUsername, hasher, context);
        Guid siteUserId = AddUser(siteUsername, hasher, context);
        Guid warehouseUserId = AddUser(warehouseUsername, hasher, context);

        AddRole(enterpriseUserId, suffix, ScopeType.Enterprise, null, context);
        AddRole(siteUserId, suffix, ScopeType.Site, ownSite.Id, context);
        AddRole(warehouseUserId, suffix, ScopeType.Warehouse, warehouse.Id, context);

        await context.SaveChangesAsync(CancellationToken.None);

        return new Fixture(
            ownOrg.Id,
            foreignOrg.Id,
            ownSite.Id,
            siblingSite.Id,
            foreignSite.Id,
            ownUnit.Id,
            siblingUnit.Id,
            first.Id,
            middle.Id,
            last.Id,
            [first.Id, middle.Id, last.Id, inactive.Id],
            siblingEmployee.Id,
            foreignEmployee.Id,
            enterpriseUsername,
            siteUsername,
            warehouseUsername,
            ownSite.Code,
            siblingSite.Code,
            foreignSite.Code,
            ownUnit.Code,
            siblingUnit.Code,
            firstName,
            middleName,
            lastName,
            $"{employeeNumber}-1");
    }

    private static Guid AddUser(string username, IPasswordHasher hasher, ApplicationDbContext context)
    {
        var user = User.Create(
            Guid.NewGuid(),
            $"{username}@test.com",
            username,
            "Scope",
            "User",
            hasher.Hash(IntegrationTestWebAppFactory.AdministratorPassword));
        context.Add(user);
        return user.Id;
    }

    private static void AddRole(
        Guid userId,
        string suffix,
        ScopeType scopeType,
        Guid? scopeId,
        ApplicationDbContext context)
    {
        var roleId = Guid.NewGuid();
        var role = Role.Create(roleId, $"Role {scopeType} {suffix}", "دور اختباري", "Employee/site scope test role");
        context.AddRange(
            role,
            RoleAllowedScopeType.Create(roleId, scopeType),
            RolePermission.Create(roleId, WellKnownDottedPermissions.OrganizationViewId),
            UserRoleScope.Create(Guid.NewGuid(), userId, roleId, scopeType, scopeId));
    }

    private sealed record Fixture(
        Guid OwnOrgId,
        Guid ForeignOrgId,
        Guid OwnSiteId,
        Guid SiblingSiteId,
        Guid ForeignSiteId,
        Guid OwnUnitId,
        Guid SiblingUnitId,
        Guid ActiveEmployeeId,
        Guid MiddleEmployeeId,
        Guid LastEmployeeId,
        Guid[] OwnEmployeeIds,
        Guid SiblingEmployeeId,
        Guid ForeignEmployeeId,
        string EnterpriseUsername,
        string SiteUsername,
        string WarehouseUsername,
        string OwnSiteCode,
        string SiblingSiteCode,
        string ForeignSiteCode,
        string OwnUnitCode,
        string SiblingUnitCode,
        string FirstName,
        string MiddleName,
        string LastName,
        string ActiveEmployeeNumber);

    private sealed record EmployeeItem(Guid Id, Guid OrgUnitId, string FullName, string EmployeeNumber, string Status);

    private sealed record SiteItem(Guid Id, Guid OrganizationId, string Name, string Code, string Status);

    private sealed record UnitItem(Guid Id, Guid SiteId, string Name, string Code, string Status);
}
