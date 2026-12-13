using System.Net;
using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Domain.Common;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.MaterialUnitConversions;
using Domain.Materials;
using Domain.Organizations;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.UnitsOfMeasure;
using Domain.UserRoleScopes;
using Domain.Users;
using Domain.WarehouseCapabilities;
using Domain.Warehouses;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Authorization;

[Collection(nameof(IntegrationTestCollection))]
public sealed class CatalogReadScopeIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public CatalogReadScopeIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task CatalogReads_AreCapabilityScopedBeforePagingAndById_AndConversionsIncludeHistory()
    {
        int baselineDomainCount;
        await using (AsyncServiceScope baselineScope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext baselineContext = baselineScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            baselineDomainCount = await baselineContext.MaterialDomains.CountAsync();
        }
        CatalogSeed seed = await SeedAsync();
        foreach ((ScopeType scopeType, Guid? scopeId, string expectedDomain) in new[]
                 {
                     (ScopeType.Enterprise, (Guid?)null, "all"),
                     (ScopeType.Site, seed.SiteId, "active"),
                     (ScopeType.Warehouse, seed.FirstWarehouseId, "active")
                 })
        {
            ScopedReader reader = await CreateScopedReaderAsync(scopeType, scopeId);
            AccessTokens tokens = await LoginAsync(reader.Username);
            Authenticate(tokens.AccessToken);

            await using (AsyncServiceScope authorizationScope = factory.Services.CreateAsyncScope())
            {
                IEffectivePermissionService authorization = authorizationScope.ServiceProvider
                    .GetRequiredService<IEffectivePermissionService>();
                (await authorization.GetEffectivePermissionCodesAsync(reader.UserId, CancellationToken.None))
                    .ShouldContain(PermissionCodes.Catalog.View);
            }

            int visibleIndex = expectedDomain == "all" ? 0 : 1;
            string expectedId = seed.Domains[visibleIndex].ToString();
            HttpResponseMessage domainsResponse = await HttpClient.GetAsync("catalog/domains?page=1&pageSize=1");
            domainsResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            using JsonDocument domainsBody = await JsonDocument.ParseAsync(await domainsResponse.Content.ReadAsStreamAsync());
            JsonElement domains = domainsBody.RootElement.GetProperty("data");
            // Existing baseline rows count for enterprise access only. Site/warehouse readers are
            // scoped to this test's unique site and warehouse, so unrelated persisted domains must
            // not inflate their expected totals.
            int expectedCount = expectedDomain == "all" ? baselineDomainCount + 3 : 1;
            domains.GetArrayLength().ShouldBe(1);
            domainsBody.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32().ShouldBe(expectedCount);

            HttpResponseMessage visible = await HttpClient.GetAsync($"catalog/domains/{expectedId}");
            visible.StatusCode.ShouldBe(HttpStatusCode.OK);
            Guid hiddenDomainId = expectedDomain == "all" ? Guid.NewGuid() : seed.Domains[0];
            (await HttpClient.GetAsync($"catalog/domains/{hiddenDomainId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            await AssertVisiblePagedAsync($"catalog/categories?materialDomainId={seed.Domains[visibleIndex]}&page=1&pageSize=1", 1);
            await AssertVisiblePagedAsync($"catalog/families?categoryId={seed.Categories[visibleIndex]}&page=1&pageSize=1", 1);
            if (expectedDomain != "all")
            {
                await AssertVisiblePagedAsync($"catalog/categories?materialDomainId={seed.Domains[0]}&page=1&pageSize=1", 0);
                await AssertVisiblePagedAsync($"catalog/families?categoryId={seed.Categories[0]}&page=1&pageSize=1", 0);
            }
            (await HttpClient.GetAsync($"catalog/categories/{seed.Categories[visibleIndex]}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await HttpClient.GetAsync($"catalog/families/{seed.Families[visibleIndex]}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await HttpClient.GetAsync($"catalog/categories/{(expectedDomain == "all" ? Guid.NewGuid() : seed.Categories[0])}"))
                .StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await HttpClient.GetAsync($"catalog/families/{(expectedDomain == "all" ? Guid.NewGuid() : seed.Families[0])}"))
                .StatusCode.ShouldBe(HttpStatusCode.NotFound);

            HttpResponseMessage materialsResponse = await HttpClient.GetAsync(
                $"catalog/materials?page=1&pageSize=1&search={Uri.EscapeDataString(seed.SearchTerm)}");
            materialsResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            using JsonDocument materialsBody = await JsonDocument.ParseAsync(await materialsResponse.Content.ReadAsStreamAsync());
            materialsBody.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32()
                .ShouldBe(expectedDomain == "all" ? 3 : 1);

            Guid visibleMaterial = seed.Materials[visibleIndex];
            Guid hiddenMaterial = expectedDomain == "all" ? seed.Materials[2] : seed.Materials[0];
            (await HttpClient.GetAsync($"catalog/materials/{visibleMaterial}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            if (expectedDomain != "all")
            {
                (await HttpClient.GetAsync($"catalog/materials/{hiddenMaterial}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            }
            await AssertVisiblePagedAsync($"catalog/materials/{visibleMaterial}/unit-conversions?includeArchived=true&page=1&pageSize=10", 1);
            HttpResponseMessage history = await HttpClient.GetAsync(
                $"catalog/materials/{visibleMaterial}/unit-conversions/{seed.ArchivedConversionIds[visibleIndex]}?includeArchived=true");
            history.StatusCode.ShouldBe(HttpStatusCode.OK);
            if (expectedDomain != "all")
            {
                (await HttpClient.GetAsync(
                    $"catalog/materials/{hiddenMaterial}/unit-conversions/{seed.ArchivedConversionIds[0]}?includeArchived=true"))
                    .StatusCode.ShouldBe(HttpStatusCode.NotFound);
            }

            // Units are global within the same catalog read permission.
            (await HttpClient.GetAsync($"catalog/units-of-measure/{seed.GlobalUnitId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    private async Task AssertVisiblePagedAsync(string path, int expectedCount)
    {
        HttpResponseMessage response = await HttpClient.GetAsync(path);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using JsonDocument body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        body.RootElement.GetProperty("pagination").GetProperty("total_count").GetInt32().ShouldBe(expectedCount);
    }

    private async Task<CatalogSeed> SeedAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Catalog scope org {suffix}", $"CSO{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Catalog scope site {suffix}", $"CSS{suffix}", null);
        var firstWarehouse = Warehouse.Create(Guid.NewGuid(), site.Id, $"Scope warehouse A {suffix}", $"CWA{suffix}", "General", true);
        var secondWarehouse = Warehouse.Create(Guid.NewGuid(), site.Id, $"Scope warehouse B {suffix}", $"CWB{suffix}", "General", true);
        context.AddRange(organization, site, firstWarehouse, secondWarehouse);

        Guid[] domains = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var materials = new Guid[3];
        var categories = new Guid[3];
        var families = new Guid[3];
        var globalUnit = Guid.NewGuid();
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(globalUnit, $"Scope unit {suffix}", $"SU{suffix}", "Count"));
        for (int index = 0; index < domains.Length; index++)
        {
            string code = $"CS{suffix}{index}";
            var domain = MaterialDomain.Create(domains[index], $"Scope Domain {index} {suffix}", code);
            var category = MaterialCategory.Create(Guid.NewGuid(), domain.Id, null, $"Scope Category {index} {suffix}", $"CC{suffix}{index}");
            var family = MaterialFamily.Create(Guid.NewGuid(), category.Id, $"Scope Family {index} {suffix}", $"CF{suffix}{index}");
            categories[index] = category.Id;
            families[index] = family.Id;
            Guid unitId = index == 0 ? globalUnit : Guid.NewGuid();
            if (index != 0)
            {
                context.UnitsOfMeasure.Add(UnitOfMeasure.Create(unitId, $"Scope unit {suffix}{index}", $"SU{suffix}{index}", "Count"));
            }
            materials[index] = Guid.NewGuid();
            context.AddRange(domain, category, family, Material.Create(
                materials[index], family.Id, unitId, $"مادة Scope {index} {suffix}", $"Material Scope {index} {suffix}",
                $"MS{suffix}{index}", MaterialKind.Consumable, TrackingType.Quantity, false, null));
        }

        var activeA = WarehouseCapability.Create(Guid.NewGuid(), firstWarehouse.Id, domains[1]);
        var activeDuplicate = WarehouseCapability.Create(Guid.NewGuid(), secondWarehouse.Id, domains[1]);
        var inactive = WarehouseCapability.Create(Guid.NewGuid(), firstWarehouse.Id, domains[0]);
        inactive.SetStatus(Status.Inactive);
        context.WarehouseCapabilities.AddRange(activeA, activeDuplicate, inactive);

        var archivedConversionIds = new Guid[materials.Length];
        for (int index = 0; index < materials.Length; index++)
        {
            archivedConversionIds[index] = Guid.NewGuid();
            var sourceUnitId = Guid.NewGuid();
            context.UnitsOfMeasure.Add(UnitOfMeasure.Create(sourceUnitId, $"Scope source unit {suffix}{index}", $"SSU{suffix}{index}", "Count"));
            var archived = MaterialUnitConversion.Create(archivedConversionIds[index], materials[index], sourceUnitId,
                context.Materials.Local.Single(item => item.Id == materials[index]).BaseUnitId, 4m);
            archived.Archive();
            context.MaterialUnitConversions.Add(archived);
        }
        await context.SaveChangesAsync();
        return new CatalogSeed(site.Id, firstWarehouse.Id, domains, categories, families, materials, archivedConversionIds, globalUnit, suffix);
    }

    private async Task<ScopedReader> CreateScopedReaderAsync(ScopeType scopeType, Guid? scopeId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IPasswordHasher hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        string username = $"catalog-reader-{Guid.NewGuid():N}";
        var user = User.Create(Guid.NewGuid(), $"{username}@example.test", username, "Catalog", "Reader",
            hasher.Hash(IntegrationTestWebAppFactory.AdministratorPassword));
        var roleId = Guid.NewGuid();
        var role = Role.Create(roleId, $"Catalog read role {username}", "قارئ", "Catalog read scope integration test");
        context.AddRange(user, role, RoleAllowedScopeType.Create(roleId, scopeType),
            RolePermission.Create(roleId, scopeType == ScopeType.Enterprise
                ? WellKnownDottedPermissions.CatalogManageId
                : WellKnownDottedPermissions.CatalogViewId),
            UserRoleScope.Create(Guid.NewGuid(), user.Id, roleId, scopeType, scopeId));
        await context.SaveChangesAsync();
        return new ScopedReader(user.Id, username);
    }

    private sealed record ScopedReader(Guid UserId, string Username);

    private sealed record CatalogSeed(Guid SiteId, Guid FirstWarehouseId, Guid[] Domains, Guid[] Categories,
        Guid[] Families, Guid[] Materials, Guid[] ArchivedConversionIds, Guid GlobalUnitId, string SearchTerm);
}
