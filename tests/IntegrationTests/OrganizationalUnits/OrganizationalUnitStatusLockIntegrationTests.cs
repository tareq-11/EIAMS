using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Application.OrganizationalUnits.SetStatus;
using Domain.AuditLogs;
using Domain.Common;
using Domain.Organizations;
using Domain.OrganizationalUnits;
using Domain.Sites;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.OrganizationalUnits;

[Collection(nameof(IntegrationTestCollection))]
public sealed class OrganizationalUnitStatusLockIntegrationTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public OrganizationalUnitStatusLockIntegrationTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task DeactivateSubtree_Should_WriteExactlyOneAuditRow_AndDeactivateEveryUnit()
    {
        await AuthenticateAsAdministratorAsync();
        (Guid siteId, Guid rootId, Guid childId, Guid grandChildId) = await SeedTreeAsync();

        HttpResponseMessage response = await DeactivateAsync(rootId);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        Dictionary<Guid, Status> statuses = await db.OrganizationalUnits
            .AsNoTracking()
            .Where(unit => unit.SiteId == siteId)
            .ToDictionaryAsync(unit => unit.Id, unit => unit.Status);

        statuses.Count.ShouldBe(3);
        statuses[rootId].ShouldBe(Status.Inactive);
        statuses[childId].ShouldBe(Status.Inactive);
        statuses[grandChildId].ShouldBe(Status.Inactive);

        List<AuditLog> audits = await db.AuditLogs
            .AsNoTracking()
            .Where(log => log.CommandName == nameof(SetOrganizationalUnitStatusCommand)
                && log.EntityId == rootId)
            .ToListAsync();

        audits.Count.ShouldBe(1);
        AuditLog audit = audits[0];
        audit.Action.ShouldBe(AuditActions.Deactivate);
        audit.EntityType.ShouldBe("OrganizationalUnit");
        audit.Summary.ShouldNotBeNull();

        using var summary = JsonDocument.Parse(audit.Summary!);
        JsonElement affected = summary.RootElement.GetProperty("affectedUnitIds");
        affected.GetProperty("count").GetInt32().ShouldBe(3);
        Guid[] sample = affected.GetProperty("sample").EnumerateArray()
            .Select(item => item.GetGuid())
            .ToArray();
        Guid[] expected = [rootId, childId, grandChildId];
        sample.OrderBy(id => id).ShouldBe(expected.OrderBy(id => id));
        affected.GetProperty("sha256").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task DeactivateLargeSubtree_Should_CommitAndKeepAuditSummaryWithinLimit()
    {
        await AuthenticateAsAdministratorAsync();
        (Guid siteId, Guid rootId, Guid _, Guid _) = await SeedTreeAsync();

        // A plain JSON array of Guids crosses AuditLog.MaxSummaryBytes at ~420 ids. With the two
        // original children this subtree has 433 units, so the old payload rolled the operation back.
        const int extraUnits = 430;
        await SeedChildrenAsync(siteId, rootId, extraUnits);

        HttpResponseMessage response = await DeactivateAsync(rootId);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        (await db.OrganizationalUnits.AsNoTracking()
            .CountAsync(unit => unit.SiteId == siteId && unit.Status == Status.Inactive))
            .ShouldBe(extraUnits + 3);

        List<AuditLog> audits = await db.AuditLogs
            .AsNoTracking()
            .Where(log => log.CommandName == nameof(SetOrganizationalUnitStatusCommand)
                && log.EntityId == rootId)
            .ToListAsync();

        audits.Count.ShouldBe(1);
        audits[0].Summary.ShouldNotBeNull();
        Encoding.UTF8.GetByteCount(audits[0].Summary!).ShouldBeLessThanOrEqualTo(AuditLog.MaxSummaryBytes);

        using var summary = JsonDocument.Parse(audits[0].Summary!);
        JsonElement affected = summary.RootElement.GetProperty("affectedUnitIds");
        affected.GetProperty("count").GetInt32().ShouldBe(extraUnits + 3);
        affected.GetProperty("sample").EnumerateArray().Count().ShouldBeLessThanOrEqualTo(16);
        affected.GetProperty("sha256").GetString()!.Length.ShouldBe(64);
    }

    [Fact]
    public async Task AuditFailureAfterStateWrites_Should_RollBackStatuses_AndWriteNoAuditRows()
    {
        await AuthenticateAsAdministratorAsync();
        (Guid siteId, Guid rootId, Guid childId, Guid grandChildId) = await SeedTreeAsync();

        int auditBaseline;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            auditBaseline = await db.AuditLogs.CountAsync();
        }

        HttpResponseMessage response;
        AuditFailureProbe.Arm();
        try
        {
            response = await DeactivateAsync(rootId);
        }
        finally
        {
            AuditFailureProbe.Disarm();
        }

        // The poison subject makes the second SaveChanges throw before any header is committed.
        response.IsSuccessStatusCode.ShouldBeFalse();

        // Independent scope/DbContext: nothing tracked by the failed request can hide the rollback.
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            Dictionary<Guid, Status> statuses = await db.OrganizationalUnits
                .AsNoTracking()
                .Where(unit => unit.SiteId == siteId)
                .ToDictionaryAsync(unit => unit.Id, unit => unit.Status);

            statuses.Count.ShouldBe(3);
            statuses[rootId].ShouldBe(Status.Active);
            statuses[childId].ShouldBe(Status.Active);
            statuses[grandChildId].ShouldBe(Status.Active);

            (await db.AuditLogs.CountAsync()).ShouldBe(auditBaseline);
            (await db.AuditLogs.CountAsync(log =>
                log.CommandName == nameof(SetOrganizationalUnitStatusCommand)
                && log.EntityId == rootId)).ShouldBe(0);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChildCreationAndDeactivation_Should_SerializeInEitherOrdering(bool deactivateFirst)
    {
        await AuthenticateAsAdministratorAsync();
        (Guid siteId, Guid rootId, Guid _, Guid _) = await SeedTreeAsync();
        string code = $"NEW{Guid.NewGuid():N}"[..17];

        await using (IntegrationTestWebAppFactory.PostgresAdvisoryLockLease lease =
            await factory.HoldApplicationLockAsync(SiteLockKey(siteId)))
        {
            // The first operation is provably blocked on the site lock before the lease is released.
            Task<HttpResponseMessage> first = deactivateFirst
                ? DeactivateAsync(rootId)
                : CreateUnitAsync(siteId, rootId, code, OrganizationalUnitType.Directorate);

            await lease.WaitUntilContendedAsync();
            await lease.ReleaseAsync();

            HttpResponseMessage firstResponse = await first;
            firstResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        if (deactivateFirst)
        {
            // Deactivation won the lock: a child can no longer be created under it.
            HttpResponseMessage createResponse = await CreateUnitAsync(
                siteId, rootId, code, OrganizationalUnitType.Directorate);

            createResponse.IsSuccessStatusCode.ShouldBeFalse();
            (await db.OrganizationalUnits.AsNoTracking()
                .CountAsync(unit => unit.SiteId == siteId && unit.Code == code)).ShouldBe(0);
        }
        else
        {
            // Creation won the lock: the subsequent subtree deactivation includes the new child.
            HttpResponseMessage deactivateResponse = await DeactivateAsync(rootId);
            deactivateResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

            OrganizationalUnit? created = await db.OrganizationalUnits.AsNoTracking()
                .SingleOrDefaultAsync(unit => unit.SiteId == siteId && unit.Code == code);
            created.ShouldNotBeNull();
            created.Status.ShouldBe(Status.Inactive);
        }
    }

    [Fact]
    public async Task OverlappingSubtreeStatusOperations_Should_NotDeadlock()
    {
        await AuthenticateAsAdministratorAsync();
        (Guid siteId, Guid rootId, Guid childId, Guid grandChildId) = await SeedTreeAsync();

        await using (IntegrationTestWebAppFactory.PostgresAdvisoryLockLease lease =
            await factory.HoldApplicationLockAsync(SiteLockKey(siteId)))
        {
            Task<HttpResponseMessage> rootTask = DeactivateAsync(rootId);
            Task<HttpResponseMessage> childTask = DeactivateAsync(childId);

            await lease.WaitUntilContendedAsync(2);
            await lease.ReleaseAsync();

            // A 40P01 deadlock would surface here as a failed response instead of OK. The shared
            // site-wide advisory lock (and the ordered row locks) serialize the two trees.
            HttpResponseMessage rootResponse = await rootTask;
            HttpResponseMessage childResponse = await childTask;
            rootResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            childResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Dictionary<Guid, Status> statuses = await db.OrganizationalUnits
            .AsNoTracking()
            .Where(unit => unit.SiteId == siteId)
            .ToDictionaryAsync(unit => unit.Id, unit => unit.Status);

        statuses.Count.ShouldBe(3);
        statuses[rootId].ShouldBe(Status.Inactive);
        statuses[childId].ShouldBe(Status.Inactive);
        statuses[grandChildId].ShouldBe(Status.Inactive);
    }

    [Fact]
    public async Task RootCreationWhileSiteLockHeld_Should_WaitThenSucceed()
    {
        await AuthenticateAsAdministratorAsync();
        Guid siteId = await SeedSiteAsync();
        string code = $"ROOT{Guid.NewGuid():N}"[..17];

        await using IntegrationTestWebAppFactory.PostgresAdvisoryLockLease lease =
            await factory.HoldApplicationLockAsync(SiteLockKey(siteId));

        Task<HttpResponseMessage> createTask = CreateUnitAsync(siteId, null, code, OrganizationalUnitType.Sector);

        await lease.WaitUntilContendedAsync();
        await lease.ReleaseAsync();

        HttpResponseMessage response = await createTask;
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        ApiEnvelope<CreatedUnit>? body = await response.Content.ReadFromJsonAsync<ApiEnvelope<CreatedUnit>>();
        body.ShouldNotBeNull();
        body.Data.Id.ShouldNotBe(Guid.Empty);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        OrganizationalUnit? created = await db.OrganizationalUnits.AsNoTracking()
            .SingleOrDefaultAsync(unit => unit.Id == body.Data.Id);

        created.ShouldNotBeNull();
        created.SiteId.ShouldBe(siteId);
        created.ParentId.ShouldBeNull();
        created.Status.ShouldBe(Status.Active);
    }

    private static string SiteLockKey(Guid siteId) => $"organizational-unit-tree:{siteId}";

    private Task<HttpResponseMessage> DeactivateAsync(Guid unitId) =>
        HttpClient.PutAsJsonAsync(
            $"organizational-units/{unitId}/status",
            new { status = (int)Status.Inactive });

    private Task<HttpResponseMessage> CreateUnitAsync(
        Guid siteId,
        Guid? parentId,
        string code,
        OrganizationalUnitType unitType) =>
        HttpClient.PostAsJsonAsync("organizational-units", new
        {
            siteId,
            parentId,
            name = $"Unit {code}",
            code,
            unitType = OrganizationalUnitTypes.ToArabic(unitType)
        });

    private async Task<Guid> SeedSiteAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..12];

        var organization = Organization.Create(Guid.NewGuid(), $"Org {suffix}", $"ORG{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Site {suffix}", $"S{suffix}", null);

        db.AddRange(organization, site);
        await db.SaveChangesAsync();

        return site.Id;
    }

    private async Task<(Guid SiteId, Guid RootId, Guid ChildId, Guid GrandChildId)> SeedTreeAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..12];

        var organization = Organization.Create(Guid.NewGuid(), $"Org {suffix}", $"ORG{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Site {suffix}", $"S{suffix}", null);
        var root = OrganizationalUnit.Create(
            Guid.NewGuid(), site.Id, null, $"Sector {suffix}", $"R{Guid.NewGuid():N}"[..17], OrganizationalUnitType.Sector);
        var child = OrganizationalUnit.Create(
            Guid.NewGuid(), site.Id, root.Id, $"Directorate {suffix}", $"C{Guid.NewGuid():N}"[..17], OrganizationalUnitType.Directorate);
        var grandChild = OrganizationalUnit.Create(
            Guid.NewGuid(), site.Id, child.Id, $"Department {suffix}", $"D{Guid.NewGuid():N}"[..17], OrganizationalUnitType.Department);

        db.AddRange(organization, site, root, child, grandChild);
        await db.SaveChangesAsync();

        return (site.Id, root.Id, child.Id, grandChild.Id);
    }

    private async Task SeedChildrenAsync(Guid siteId, Guid rootId, int count)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var units = new List<OrganizationalUnit>(count);
        for (int index = 0; index < count; index++)
        {
            units.Add(OrganizationalUnit.Create(
                Guid.NewGuid(),
                siteId,
                rootId,
                $"Large unit {index}",
                $"L{index:D6}",
                OrganizationalUnitType.Directorate));
        }

        db.AddRange(units);
        await db.SaveChangesAsync();
    }

    private sealed record CreatedUnit(Guid Id);
}
