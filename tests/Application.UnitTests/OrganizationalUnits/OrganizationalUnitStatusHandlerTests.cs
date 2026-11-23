using Application.Abstractions.Audit;
using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.OrganizationalUnits.Create;
using Application.OrganizationalUnits.SetStatus;
using Application.UnitTests.Abstractions;
using Domain.AuditLogs;
using Domain.Common;
using Domain.Employees;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Sites;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SharedKernel;

namespace Application.UnitTests.OrganizationalUnits;

public sealed class OrganizationalUnitStatusHandlerTests : BaseHandlerTest
{
    [Fact]
    public void AuditActions_All_Should_Include_Reactivate()
    {
        AuditActions.All.ShouldContain(AuditActions.Reactivate);
    }

    [Fact]
    public void Descriptor_Suppression_Should_Be_Additive_And_Return_A_Snapshot()
    {
        var descriptor = new AuditOperationDescriptor(
            Guid.NewGuid(), null, null, null, null, AuditOperationKind.Http);

        descriptor.SuppressEntityType("OrganizationalUnit");
        descriptor.SuppressEntityType("Employee");
        descriptor.SuppressEntityType("OrganizationalUnit");

        IReadOnlySet<string> snapshot = descriptor.SuppressedEntityTypes;
        snapshot.Count.ShouldBe(2);
        snapshot.ShouldContain("OrganizationalUnit");
        snapshot.ShouldContain("Employee");

        descriptor.SuppressEntityType("Site");
        snapshot.ShouldNotContain("Site");
        descriptor.SuppressedEntityTypes.ShouldContain("Site");
    }

    [Fact]
    public async Task Deactivate_Should_Set_The_Entire_Subtree_Inactive()
    {
        (TestDbContext context, _, Guid rootId, Guid childId, Guid grandChildId) = await SeedTreeAsync();

        SetOrganizationalUnitStatusCommandHandler handler = CreateStatusHandler(context);

        Result result = await handler.Handle(
            new SetOrganizationalUnitStatusCommand(childId, Status.Inactive),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == childId)).Status.ShouldBe(Status.Inactive);
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == grandChildId)).Status.ShouldBe(Status.Inactive);
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == rootId)).Status.ShouldBe(Status.Active);
    }

    [Fact]
    public async Task Deactivate_Should_Fail_When_A_Descendant_Has_An_Employee()
    {
        (TestDbContext context, _, _, Guid childId, Guid grandChildId) = await SeedTreeAsync();
        context.Employees.Add(Employee.Create(Guid.NewGuid(), grandChildId, "Employee", "EMP-1", null, null, "+963931234567"));
        await context.SaveChangesAsync();

        SetOrganizationalUnitStatusCommandHandler handler = CreateStatusHandler(context);

        Result result = await handler.Handle(
            new SetOrganizationalUnitStatusCommand(childId, Status.Inactive),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.EmployeeBlocksDeactivate(grandChildId));
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == childId)).Status.ShouldBe(Status.Active);
    }

    [Fact]
    public async Task Reactivate_Should_Fail_When_An_Ancestor_Is_Inactive()
    {
        (TestDbContext context, _, Guid rootId, Guid childId, Guid grandChildId) = await SeedTreeAsync();
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == rootId)).SetStatus(Status.Inactive);
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == childId)).SetStatus(Status.Inactive);
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == grandChildId)).SetStatus(Status.Inactive);
        await context.SaveChangesAsync();

        SetOrganizationalUnitStatusCommandHandler handler = CreateStatusHandler(context);

        Result result = await handler.Handle(
            new SetOrganizationalUnitStatusCommand(childId, Status.Active),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.ParentNotActiveForReactivate(childId));
    }

    [Fact]
    public async Task Reactivate_Should_Fail_When_Two_Units_In_The_Subtree_Share_A_Code()
    {
        await using TestDbContext context = CreateDbContext();
        var organizationId = Guid.NewGuid();
        var siteId = Guid.NewGuid();
        context.Organizations.Add(Organization.Create(organizationId, "Organization", "ORG-1"));
        context.Sites.Add(Site.Create(siteId, organizationId, "Site", "SITE-1", null));

        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var grandChildId = Guid.NewGuid();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            rootId, siteId, null, "Root", "ROOT", OrganizationalUnitType.Directorate));
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            childId, siteId, rootId, "Child", "DUP", OrganizationalUnitType.Department));
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            grandChildId, siteId, childId, "Grand", "DUP", OrganizationalUnitType.Section));
        await context.SaveChangesAsync();
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == childId)).SetStatus(Status.Inactive);
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == grandChildId)).SetStatus(Status.Inactive);
        await context.SaveChangesAsync();

        SetOrganizationalUnitStatusCommandHandler handler = CreateStatusHandler(context);

        Result result = await handler.Handle(
            new SetOrganizationalUnitStatusCommand(childId, Status.Active),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("OrganizationalUnits.CodeConflictOnReactivate");
    }

    [Fact]
    public async Task Reactivate_Should_Fail_When_Code_Conflicts_With_An_External_Active_Unit()
    {
        (TestDbContext context, Guid siteId, _, Guid childId, Guid grandChildId) = await SeedTreeAsync();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            Guid.NewGuid(), siteId, null, "Other", "GRAND", OrganizationalUnitType.Directorate));
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == childId)).SetStatus(Status.Inactive);
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == grandChildId)).SetStatus(Status.Inactive);
        await context.SaveChangesAsync();

        SetOrganizationalUnitStatusCommandHandler handler = CreateStatusHandler(context);

        Result result = await handler.Handle(
            new SetOrganizationalUnitStatusCommand(childId, Status.Active),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("OrganizationalUnits.CodeConflictOnReactivate");
    }

    [Fact]
    public async Task Reactivate_Should_Set_The_Subtree_Active_When_Ancestors_Are_Active()
    {
        (TestDbContext context, _, _, Guid childId, Guid grandChildId) = await SeedTreeAsync();
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == childId)).SetStatus(Status.Inactive);
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == grandChildId)).SetStatus(Status.Inactive);
        await context.SaveChangesAsync();

        SetOrganizationalUnitStatusCommandHandler handler = CreateStatusHandler(context);

        Result result = await handler.Handle(
            new SetOrganizationalUnitStatusCommand(childId, Status.Active),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == childId)).Status.ShouldBe(Status.Active);
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == grandChildId)).Status.ShouldBe(Status.Active);
    }

    [Fact]
    public async Task SetStatus_Should_Return_Forbidden_Without_Manage_Permission()
    {
        (TestDbContext context, _, _, Guid childId, _) = await SeedTreeAsync();
        IScopeAuthorizationService scopes = CreateScopes();
        scopes.HasPermissionInScopeAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(false);

        SetOrganizationalUnitStatusCommandHandler handler = CreateStatusHandler(context, scopes);

        Result result = await handler.Handle(
            new SetOrganizationalUnitStatusCommand(childId, Status.Inactive),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.Forbidden);
    }

    [Fact]
    public async Task SetStatus_Should_Return_NotFound_When_Unit_Is_Out_Of_Scope()
    {
        (TestDbContext context, _, _, Guid childId, _) = await SeedTreeAsync();
        IScopeAuthorizationService scopes = CreateScopes();
        scopes.CanAccessOrganizationalUnitAsync(
                Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(false);

        SetOrganizationalUnitStatusCommandHandler handler = CreateStatusHandler(context, scopes);

        Result result = await handler.Handle(
            new SetOrganizationalUnitStatusCommand(childId, Status.Inactive),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.NotFound(childId));
    }

    [Fact]
    public async Task Create_Should_Fail_When_Parent_Is_Inactive()
    {
        (TestDbContext context, Guid siteId, Guid rootId, _, _) = await SeedTreeAsync();
        (await context.OrganizationalUnits.SingleAsync(unit => unit.Id == rootId)).SetStatus(Status.Inactive);
        await context.SaveChangesAsync();

        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        var handler = new CreateOrganizationalUnitCommandHandler(
            context,
            CreatePassthroughTransaction(),
            CreateApplicationLock(),
            userContext,
            CreateScopes(),
            Substitute.For<IDatabaseExceptionClassifier>());

        Result<Guid> result = await handler.Handle(
            new CreateOrganizationalUnitCommand(siteId, rootId, "Child", "NEW-CODE", "إدارة"),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(OrganizationalUnitErrors.ParentInactive(rootId));
        (await context.OrganizationalUnits.CountAsync()).ShouldBe(3);
    }

    private static SetOrganizationalUnitStatusCommandHandler CreateStatusHandler(
        TestDbContext context,
        IScopeAuthorizationService? scopes = null)
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        IApplicationLock applicationLock = Substitute.For<IApplicationLock>();
        applicationLock.AcquireAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        IOrganizationalUnitRowLock rowLock = Substitute.For<IOrganizationalUnitRowLock>();
        rowLock.AcquireAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        return new SetOrganizationalUnitStatusCommandHandler(
            context,
            CreatePassthroughTransaction(),
            applicationLock,
            rowLock,
            userContext,
            scopes ?? CreateScopes(),
            Substitute.For<IAuditOperationContextAccessor>());
    }

    private static IScopeAuthorizationService CreateScopes()
    {
        IScopeAuthorizationService scopes = Substitute.For<IScopeAuthorizationService>();
        scopes.CanAccessOrganizationalUnitAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(true);
        scopes.HasPermissionInScopeAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(true);
        return scopes;
    }

    private static async Task<(TestDbContext Context, Guid SiteId, Guid RootId, Guid ChildId, Guid GrandChildId)> SeedTreeAsync()
    {
        TestDbContext context = CreateDbContext();
        var organizationId = Guid.NewGuid();
        var siteId = Guid.NewGuid();
        context.Organizations.Add(Organization.Create(organizationId, "Organization", "ORG-1"));
        context.Sites.Add(Site.Create(siteId, organizationId, "Site", "SITE-1", null));

        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var grandChildId = Guid.NewGuid();
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            rootId, siteId, null, "Root", "ROOT", OrganizationalUnitType.Directorate));
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            childId, siteId, rootId, "Child", "CHILD", OrganizationalUnitType.Department));
        context.OrganizationalUnits.Add(OrganizationalUnit.Create(
            grandChildId, siteId, childId, "Grand", "GRAND", OrganizationalUnitType.Section));
        await context.SaveChangesAsync();

        return (context, siteId, rootId, childId, grandChildId);
    }
}
