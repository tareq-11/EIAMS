using Application.Abstractions.Authorization;
using Domain.Common;
using Domain.Permissions;
using Domain.Roles;
using Infrastructure.Database;
using Infrastructure.DomainEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using SharedKernel;

namespace Application.UnitTests.InventoryBalances.Repair;

public sealed class InventoryBalanceRepairPermissionCatalogTests
{
    [Fact]
    public void BalanceRepairPermissions_AreArabicAssignableAndNeverSeededToRoles()
    {
        using ApplicationDbContext context = BuildContextWithoutConnecting();
        IModel model = context.GetService<IDesignTimeModel>().Model;
        var permissions = model.FindEntityType(typeof(Permission))!
            .GetSeedData()
            .ToDictionary(seed => (Guid)Property(seed, "Id")!);

        AssertSeededPermission(
            permissions[WellKnownDottedPermissions.InventoryBalanceVerifyId],
            PermissionCodes.Inventory.BalanceVerify,
            "معاينة فروقات الأرصدة");
        AssertSeededPermission(
            permissions[WellKnownDottedPermissions.InventoryBalanceRepairId],
            PermissionCodes.Inventory.BalanceRepair,
            "إصلاح فروقات الأرصدة");

        PermissionVocabulary.DottedV1Codes.ShouldContain(PermissionCodes.Inventory.BalanceVerify);
        PermissionVocabulary.DottedV1Codes.ShouldContain(PermissionCodes.Inventory.BalanceRepair);
        WellKnownDottedPermissions.SystemAdministratorPermissionIds
            .ShouldNotContain(WellKnownDottedPermissions.InventoryBalanceVerifyId);
        WellKnownDottedPermissions.SystemAdministratorPermissionIds
            .ShouldNotContain(WellKnownDottedPermissions.InventoryBalanceRepairId);

        var seededRoleIds = WellKnownRoles.SeededIds.ToHashSet();
        var roleGrants = model.FindEntityType(typeof(RolePermission))!
            .GetSeedData()
            .Where(seed => seededRoleIds.Contains((Guid)Property(seed, "RoleId")!))
            .Select(seed => (Guid)Property(seed, "PermissionId")!)
            .ToHashSet();
        roleGrants.ShouldNotContain(WellKnownDottedPermissions.InventoryBalanceVerifyId);
        roleGrants.ShouldNotContain(WellKnownDottedPermissions.InventoryBalanceRepairId);

        var scopeSeeds = model.FindEntityType(typeof(PermissionAllowedScopeType))!
            .GetSeedData()
            .Select(seed => new
            {
                PermissionId = (Guid)Property(seed, "PermissionId")!,
                ScopeType = ReadScopeType(Property(seed, "ScopeType")!)
            })
            .Where(seed => seed.PermissionId == WellKnownDottedPermissions.InventoryBalanceVerifyId ||
                seed.PermissionId == WellKnownDottedPermissions.InventoryBalanceRepairId)
            .ToArray();
        scopeSeeds.Where(seed => seed.PermissionId == WellKnownDottedPermissions.InventoryBalanceVerifyId)
            .Select(seed => seed.ScopeType)
            .ToHashSet()
            .SetEquals([ScopeType.Enterprise, ScopeType.Site, ScopeType.Warehouse])
            .ShouldBeTrue();
        scopeSeeds.Where(seed => seed.PermissionId == WellKnownDottedPermissions.InventoryBalanceRepairId)
            .Select(seed => seed.ScopeType)
            .ToArray()
            .ShouldBe([ScopeType.Warehouse]);
    }

    private static void AssertSeededPermission(object seed, string code, string nameAr)
    {
        ((string)Property(seed, "Code")!).ShouldBe(code);
        ((string)Property(seed, "NameAr")!).ShouldBe(nameAr);
        ((string)Property(seed, "DescriptionAr")!).ShouldNotBeNullOrWhiteSpace();
    }

    private static object? Property(object seed, string name) =>
        seed is IDictionary<string, object> dictionary
            ? dictionary[name]
            : seed.GetType().GetProperty(name)?.GetValue(seed);

    private static ScopeType ReadScopeType(object value) => value is ScopeType scope
        ? scope
        : Enum.Parse<ScopeType>((string)value);

    private static ApplicationDbContext BuildContextWithoutConnecting()
    {
        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=dummy")
            .Options;
        return new ApplicationDbContext(options, new NoOpDomainEventsDispatcher());
    }

    private sealed class NoOpDomainEventsDispatcher : IDomainEventsDispatcher
    {
        public Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
