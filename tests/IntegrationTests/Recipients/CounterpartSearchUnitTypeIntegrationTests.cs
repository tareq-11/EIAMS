using Application.Abstractions.Authorization;
using Application.Abstractions.Pagination;
using Application.Abstractions.Recipients;
using Domain.Common;
using Domain.Organizations;
using Domain.OrganizationalUnits;
using Domain.Sites;
using Infrastructure.Database;
using Infrastructure.Recipients;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Recipients;

/// <summary>
/// The counterpart search projection reads the stored unit-type column directly with
/// <c>EF.Property&lt;string&gt;</c> (the resolve path converts after materialisation). This test
/// runs that projection against the disposable PostgreSQL 17 Testcontainers database - the
/// InMemory provider cannot exercise relational translation - and asserts the stored Arabic
/// value is returned, not the CLR enum name and not a translation error.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class CounterpartSearchUnitTypeIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public CounterpartSearchUnitTypeIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task SearchActiveAsync_ShouldReturnStoredArabicUnitType_OnPostgres()
    {
        (Guid userId, _) = await RegisterAndLoginAsync();

        string suffix = Guid.NewGuid().ToString("N")[..10];
        var unitId = Guid.NewGuid();

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;
        ApplicationDbContext context = services.GetRequiredService<ApplicationDbContext>();
        IScopeAuthorizationService scopes = services.GetRequiredService<IScopeAuthorizationService>();

        var organization = Organization.Create(Guid.NewGuid(), $"Counterpart org {suffix}", $"CPORG-{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Counterpart site {suffix}", $"CPS-{suffix}", "North");
        var unit = OrganizationalUnit.Create(
            unitId, site.Id, null, $"Counterpart Unit {suffix}", $"CPU-{suffix}", OrganizationalUnitType.Directorate);
        context.AddRange(organization, site, unit);
        await context.SaveChangesAsync(CancellationToken.None);

        // The converter writes the Arabic value ("مديرية") into the varchar column.
        string expectedArabic = OrganizationalUnitTypes.ToArabic(OrganizationalUnitType.Directorate);

        var resolver = new CounterpartResolver(context, scopes);
        PagedResult<CounterpartResolution> result = await resolver.SearchActiveAsync(
            userId,
            $"Counterpart Unit {suffix}",
            OperationType.Issue,
            PartyType.OrganizationalUnit,
            1,
            20,
            CancellationToken.None);

        CounterpartResolution found = result.Items.Single(item => item.Id == unitId);
        found.SecondaryLabelAr.ShouldBe(expectedArabic);
        found.Type.ShouldBe(PartyType.OrganizationalUnit);
    }
}
