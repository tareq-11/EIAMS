using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Reports.Dashboard;
using Application.UnitTests.Abstractions;
using Domain.Warehouses;
using SharedKernel;

namespace Application.UnitTests.Reports;

public sealed class GetDashboardReportQueryHandlerTests : BaseHandlerTest
{
    [Fact]
    public async Task Handle_ShouldNullEverySection_WhenUserHoldsOnlyReportView()
    {
        // Arrange: report.view opens the dashboard (outer scope), but no section permission is held.
        await using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Warehouse", "WH-DASH", "General", true));
        await context.SaveChangesAsync();
        var handler = new GetDashboardReportQueryHandler(
            context, UserContext(), Authorization(PermissionCodes.Reports.View), DateTimeProvider());

        // Act
        Result<DashboardReportResponse> result = await handler.Handle(
            new GetDashboardReportQuery(null), CancellationToken.None);

        // Assert: core counters stay populated; each nullable section is withheld as null.
        result.IsSuccess.ShouldBeTrue();
        result.Value.WarehouseCount.ShouldBe(1);
        result.Value.AssetCount.ShouldBeNull();
        result.Value.ActiveCustodyCount.ShouldBeNull();
        result.Value.OpenDocumentCount.ShouldBeNull();
        result.Value.ActiveInventoryCountCount.ShouldBeNull();
    }

    [Fact]
    public async Task Handle_ShouldPopulateOnlySections_WhenUserHoldsTheirViewPermissions()
    {
        // Arrange: asset.view also gates custodies (PermissionCodes.Custodies.View == asset.view).
        await using TestDbContext context = CreateDbContext();
        context.Warehouses.Add(Warehouse.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Warehouse", "WH-DASH", "General", true));
        await context.SaveChangesAsync();
        var handler = new GetDashboardReportQueryHandler(
            context,
            UserContext(),
            Authorization(
                PermissionCodes.Reports.View,
                PermissionCodes.Assets.View,
                PermissionCodes.InventoryCounts.View),
            DateTimeProvider());

        // Act
        Result<DashboardReportResponse> result = await handler.Handle(
            new GetDashboardReportQuery(null), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AssetCount.ShouldBe(0);
        result.Value.ActiveCustodyCount.ShouldBe(0);
        result.Value.OpenDocumentCount.ShouldBeNull();
        result.Value.ActiveInventoryCountCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_ShouldForbidden_WhenUserHasNoReportScope()
    {
        // Arrange
        await using TestDbContext context = CreateDbContext();
        var handler = new GetDashboardReportQueryHandler(
            context,
            UserContext(),
            Authorization(),
            DateTimeProvider());

        // Act
        Result<DashboardReportResponse> result = await handler.Handle(
            new GetDashboardReportQuery(null), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    private static IUserContext UserContext()
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        return userContext;
    }

    private static IScopeAuthorizationService Authorization(params string[] permissions)
    {
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.GetWarehousePermissionScopeAsync(
                Arg.Any<Guid>(), PermissionCodes.Reports.View, Arg.Any<CancellationToken>())
            .Returns(new WarehousePermissionScope(
                permissions.Contains(PermissionCodes.Reports.View), new HashSet<Guid>()));
        authorization.HasPermissionAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => permissions.Contains(call.ArgAt<string>(1)));
        return authorization;
    }

    private static IDateTimeProvider DateTimeProvider()
    {
        IDateTimeProvider provider = Substitute.For<IDateTimeProvider>();
        provider.UtcNow.Returns(new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc));
        return provider;
    }
}
