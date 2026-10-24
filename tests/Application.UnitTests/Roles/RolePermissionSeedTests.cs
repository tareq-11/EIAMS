using Domain.Permissions;
using Domain.Roles;
using Infrastructure.Database;
using Infrastructure.DomainEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using SharedKernel;

namespace Application.UnitTests.Roles;

/// <summary>
/// Guards the seeded role-to-permission grants declared once on the EF model
/// (<c>RolePermissionConfiguration.HasData</c>), which is what both fresh databases and the
/// migrations materialise. Reading the model seed catches a silent grant regression before it can
/// reach a database.
/// </summary>
public sealed class RolePermissionSeedTests
{
    // Task §4.2: a warehouse manager at warehouse scope gets everything the keeper has (which
    // includes submit and revise) PLUS post/reject/cancel/reverse. Only the dotted vocabulary is
    // live at runtime, so this set is the effective warehouse-scoped grant set.
    private static readonly HashSet<string> ExpectedWarehouseManagerDottedCodes = new(StringComparer.Ordinal)
    {
        "catalog.view", "organization.view", "warehouse.view", "inventory.view", "document.view",
        "count.view", "asset.view", "report.view",
        "document.create", "document.update", "document.submit", "document.revise",
        "document.post", "document.reject", "document.cancel", "document.reverse",
        // count.enter joins the WH_MGR grant set (B13, matrix seed correction) and count.abort is
        // A4/RESOLUTION-011: the manager owns the full count lifecycle including aborts.
        "count.plan", "count.enter", "count.complete", "count.close", "count.abort"
    };

    [Fact]
    public void WarehouseManagerRoleSeed_Should_InheritKeeperDocumentSubmitAndRevise_AndNothingElse()
    {
        using ApplicationDbContext context = BuildContextWithoutConnecting();
        IModel model = context.GetService<IDesignTimeModel>().Model;

        Dictionary<Guid, string> codeById = ReadPermissionCodes(model);
        var dottedPermissionIds = codeById
            .Where(pair => pair.Value.Contains('.', StringComparison.Ordinal))
            .Select(pair => pair.Key)
            .ToHashSet();

        var actual = ReadRolePermissionIds(model, WellKnownRoles.WarehouseManagerId)
            .Where(dottedPermissionIds.Contains)
            .Select(permissionId => codeById[permissionId])
            .ToHashSet(StringComparer.Ordinal);

        actual.SetEquals(ExpectedWarehouseManagerDottedCodes).ShouldBeTrue(
            $"WH_MGR dotted grants were: {string.Join(", ", actual.Order(StringComparer.Ordinal))}");
        actual.ShouldContain("document.submit");
        actual.ShouldContain("document.revise");
    }

    private static Dictionary<Guid, string> ReadPermissionCodes(IModel model) =>
        model.FindEntityType(typeof(Permission))!
            .GetSeedData()
            .ToDictionary(
                seed => (Guid)ReadProperty(seed, "Id")!,
                seed => (string)ReadProperty(seed, "Code")!);

    private static HashSet<Guid> ReadRolePermissionIds(IModel model, Guid roleId) =>
        model.FindEntityType(typeof(RolePermission))!
            .GetSeedData()
            .Where(seed => (Guid)ReadProperty(seed, "RoleId")! == roleId)
            .Select(seed => (Guid)ReadProperty(seed, "PermissionId")!)
            .ToHashSet();

    private static object? ReadProperty(object seed, string propertyName) =>
        seed is IDictionary<string, object> dictionary
            ? dictionary[propertyName]
            : seed.GetType().GetProperty(propertyName)?.GetValue(seed);

    private static ApplicationDbContext BuildContextWithoutConnecting()
    {
        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();

        optionsBuilder.UseNpgsql("Host=localhost;Database=dummy");

        return new ApplicationDbContext(optionsBuilder.Options, new NoOpDomainEventsDispatcher());
    }

    private sealed class NoOpDomainEventsDispatcher : IDomainEventsDispatcher
    {
        public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }
}
