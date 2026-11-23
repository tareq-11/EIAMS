using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Domain.Common;
using Domain.ExternalParties;
using Domain.Organizations;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.UserRoleScopes;
using Domain.Users;
using Infrastructure.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Organizations;

/// <summary>
/// Enterprise-vs-Site isolation for the two System Setup directories that used to be globally
/// readable by any organization.view holder. Runs on the disposable Testcontainers database.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class OrganizationDataScopeIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public OrganizationDataScopeIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    private sealed record ScopeFixture(
        Guid OwnOrganizationId,
        Guid ForeignOrganizationId,
        Guid ExternalPartyId,
        string SiteScopedUsername);

    private async Task<ScopeFixture> SeedAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        ApplicationDbContext context = services.GetRequiredService<ApplicationDbContext>();
        IPasswordHasher hasher = services.GetRequiredService<IPasswordHasher>();

        string suffix = Guid.NewGuid().ToString("N")[..10];
        var ownOrg = Organization.Create(Guid.NewGuid(), $"Own org {suffix}", $"OWN-{suffix}");
        var foreignOrg = Organization.Create(Guid.NewGuid(), $"Foreign org {suffix}", $"FOR-{suffix}");
        var site = Site.Create(Guid.NewGuid(), ownOrg.Id, $"Own site {suffix}", $"S-{suffix}", null);
        var party = ExternalParty.Create(Guid.NewGuid(), $"طرف {suffix}", $"EP-{suffix}", null, null);
        context.AddRange(ownOrg, foreignOrg, site, party);

        string username = $"scope-{suffix}";
        var user = User.Create(
            Guid.NewGuid(), $"{username}@test.com", username, "Scope", "User",
            hasher.Hash(IntegrationTestWebAppFactory.AdministratorPassword));
        var roleId = Guid.NewGuid();
        var role = Role.Create(roleId, $"Scope role {suffix}", "دور نطاق", "Organization data scope test role");
        context.AddRange(
            user,
            role,
            RoleAllowedScopeType.Create(roleId, ScopeType.Site),
            RolePermission.Create(roleId, WellKnownDottedPermissions.OrganizationViewId),
            UserRoleScope.Create(Guid.NewGuid(), user.Id, roleId, ScopeType.Site, site.Id));
        await context.SaveChangesAsync(CancellationToken.None);

        return new ScopeFixture(ownOrg.Id, foreignOrg.Id, party.Id, username);
    }

    [Fact]
    public async Task SiteScopedCaller_SeesOnlyOwnOrganization_AndNoExternalParties()
    {
        ScopeFixture seed = await SeedAsync();
        AccessTokens tokens = await LoginAsync(seed.SiteScopedUsername);
        Authenticate(tokens.AccessToken);

        using HttpResponseMessage organizations = await HttpClient.GetAsync("organizations");
        organizations.EnsureSuccessStatusCode();
        ApiEnvelope<List<OrganizationItem>>? orgBody =
            await organizations.Content.ReadFromJsonAsync<ApiEnvelope<List<OrganizationItem>>>();
        orgBody.ShouldNotBeNull();
        orgBody.Data.Select(item => item.Id).ShouldBe([seed.OwnOrganizationId]);

        using HttpResponseMessage foreign = await HttpClient.GetAsync($"organizations/{seed.ForeignOrganizationId}");
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using HttpResponseMessage own = await HttpClient.GetAsync($"organizations/{seed.OwnOrganizationId}");
        own.StatusCode.ShouldBe(HttpStatusCode.OK);

        using HttpResponseMessage parties = await HttpClient.GetAsync("external-parties");
        parties.EnsureSuccessStatusCode();
        ApiEnvelope<List<ExternalPartyItem>>? partyBody =
            await parties.Content.ReadFromJsonAsync<ApiEnvelope<List<ExternalPartyItem>>>();
        partyBody.ShouldNotBeNull();
        partyBody.Data.ShouldBeEmpty();

        using HttpResponseMessage partyById = await HttpClient.GetAsync($"external-parties/{seed.ExternalPartyId}");
        partyById.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task EnterpriseCaller_SeesBothOrganizations_AndTheExternalParty()
    {
        ScopeFixture seed = await SeedAsync();
        await AuthenticateAsAdministratorAsync();

        // The shared Testcontainers database accumulates organizations from other tests, so the
        // seeded rows may sort beyond the first default page. Page through the entire list (the
        // endpoint caps pageSize at 100) so this assertion is independent of execution order.
        List<Guid> organizationIds = await GetAllOrganizationIdsAsync();
        organizationIds.ShouldContain(seed.OwnOrganizationId);
        organizationIds.ShouldContain(seed.ForeignOrganizationId);

        using HttpResponseMessage foreign = await HttpClient.GetAsync($"organizations/{seed.ForeignOrganizationId}");
        foreign.StatusCode.ShouldBe(HttpStatusCode.OK);

        using HttpResponseMessage partyById = await HttpClient.GetAsync($"external-parties/{seed.ExternalPartyId}");
        partyById.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<List<Guid>> GetAllOrganizationIdsAsync()
    {
        const int pageSize = 100;
        var ids = new List<Guid>();
        int page = 1;
        int totalPages;

        do
        {
            using HttpResponseMessage response =
                await HttpClient.GetAsync($"organizations?page={page}&pageSize={pageSize}");
            response.EnsureSuccessStatusCode();
            OrganizationPageEnvelope? body =
                await response.Content.ReadFromJsonAsync<OrganizationPageEnvelope>();
            body.ShouldNotBeNull();
            ids.AddRange(body.Data.Select(item => item.Id));
            totalPages = body.Pagination?.TotalPages ?? page;
            page++;
        }
        while (page <= totalPages);

        return ids;
    }

    private sealed record OrganizationPageEnvelope(
        bool Success,
        List<OrganizationItem> Data,
        OrganizationPagination? Pagination);

    private sealed record OrganizationPagination(
        int Page,
        [property: JsonPropertyName("total_pages")] int? TotalPages);

    private sealed record OrganizationItem(Guid Id, string Name, string Code, string Status);
    private sealed record ExternalPartyItem(Guid Id, string NameAr);
}
