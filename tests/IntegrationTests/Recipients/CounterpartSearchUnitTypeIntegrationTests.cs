using Application.Abstractions.Authorization;
using Application.Abstractions.Pagination;
using Application.Abstractions.Recipients;
using Domain.Common;
using Domain.Employees;
using Domain.ExternalParties;
using Domain.Organizations;
using Domain.OrganizationalUnits;
using Domain.Sites;
using Infrastructure.Database;
using Infrastructure.Recipients;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Recipients;

/// <summary>
/// Counterpart search projections are combined by relational set operations, so every projected
/// member must be bound on every branch. These tests exercise the projections against disposable
/// PostgreSQL 17, including the translated unit type and null unit types on other party kinds.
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

    [Fact]
    public async Task SearchActiveAsync_ShouldCombineMixedPartyProjectionsAndPreservePagination_OnPostgres()
    {
        (Guid userId, _) = await RegisterAndLoginAsync();

        string suffix = Guid.NewGuid().ToString("N")[..10];
        var siteId = Guid.NewGuid();
        var unitId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var externalPartyId = Guid.NewGuid();

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IScopeAuthorizationService scopes = scope.ServiceProvider.GetRequiredService<IScopeAuthorizationService>();

        var organization = Organization.Create(Guid.NewGuid(), $"Counterpart matrix org {suffix}", $"CMO-{suffix}");
        var site = Site.Create(siteId, organization.Id, $"Counterpart matrix site {suffix}", $"CMS-{suffix}", "North");
        var unit = OrganizationalUnit.Create(
            unitId, site.Id, null, $"Counterpart matrix unit {suffix}", $"CMU-{suffix}", OrganizationalUnitType.Directorate);
        var employee = Employee.Create(
            employeeId, unit.Id, $"Counterpart matrix employee {suffix}", $"CME-{suffix}", "Technician", null, "+963931234567");
        var externalParty = ExternalParty.Create(
            externalPartyId, $"Counterpart matrix external {suffix}", $"CMX-{suffix}", null, null);
        context.AddRange(organization, site, unit, employee, externalParty);
        await context.SaveChangesAsync(CancellationToken.None);

        var resolver = new CounterpartResolver(context, scopes);
        string search = suffix;

        PagedResult<CounterpartResolution> issuePageOne = await resolver.SearchActiveAsync(
            userId, search, OperationType.Issue, null, 1, 2, CancellationToken.None);
        PagedResult<CounterpartResolution> issuePageTwo = await resolver.SearchActiveAsync(
            userId, search, OperationType.Issue, null, 2, 2, CancellationToken.None);

        issuePageOne.TotalItems.ShouldBe(3);
        issuePageOne.Items.Count.ShouldBe(2);
        issuePageTwo.TotalItems.ShouldBe(3);
        issuePageTwo.Items.Count.ShouldBe(1);
        CounterpartResolution[] issueItems = issuePageOne.Items.Concat(issuePageTwo.Items).ToArray();
        issueItems.Select(item => item.Id).OrderBy(id => id)
            .ShouldBe(new[] { employeeId, siteId, unitId }.OrderBy(id => id));
        issueItems.ShouldNotContain(item => item.Id == externalPartyId);
        issueItems.Single(item => item.Id == unitId).SecondaryLabelAr
            .ShouldBe(OrganizationalUnitTypes.ToArabic(OrganizationalUnitType.Directorate));
        issueItems.Single(item => item.Id == employeeId).SecondaryLabelAr.ShouldBe("Technician");
        issueItems.Single(item => item.Id == siteId).SecondaryLabelAr.ShouldBe($"CMS-{suffix}");

        PagedResult<CounterpartResolution> transfer = await resolver.SearchActiveAsync(
            userId, search, OperationType.Transfer, null, 1, 10, CancellationToken.None);

        transfer.TotalItems.ShouldBe(4);
        transfer.Items.Count.ShouldBe(4);
        transfer.Items.Select(item => item.Id).ShouldContain(externalPartyId);
        transfer.Items.Single(item => item.Id == externalPartyId).SecondaryLabelAr.ShouldBe($"CMX-{suffix}");
    }
}
