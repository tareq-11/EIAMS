using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.UnitTests.Abstractions;
using Application.Users.Create;
using Domain.Common;
using Domain.Roles;
using Domain.UserRoleScopes;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.UnitTests.Users;

public sealed class CreateUserCommandHandlerTests : BaseHandlerTest
{
    [Fact]
    public async Task Handle_Should_RejectDuplicateNormalizedUsername_WithoutAddingUser()
    {
        await using TestDbContext context = CreateDbContext();
        context.Users.Add(User.Create(Guid.NewGuid(), "existing@example.com", "test-user", "Existing", "User", "hash"));
        await context.SaveChangesAsync();
        var actorId = Guid.NewGuid();
        IScopeAuthorizationService scopes = Substitute.For<IScopeAuthorizationService>();
        scopes.HasPermissionAsync(actorId, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        scopes.GetUserAssignmentAsync(actorId, Arg.Any<CancellationToken>())
            .Returns(new UserAuthorizationAssignment(Guid.NewGuid(), actorId, Guid.NewGuid(), ScopeType.Enterprise, null));
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(actorId);
        IApplicationTransaction transaction = Substitute.For<IApplicationTransaction>();
        transaction.ExecuteAsync(
                Arg.Any<Func<CancellationToken, Task<Result<CreateUserResponse>>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Func<CancellationToken, Task<Result<CreateUserResponse>>>>(0)(
                call.ArgAt<CancellationToken>(1)));
        IApplicationLock applicationLock = Substitute.For<IApplicationLock>();
        applicationLock.AcquireAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var handler = new CreateUserCommandHandler(
            context, transaction, applicationLock, userContext, scopes, Substitute.For<IPasswordHasher>());

        Result<CreateUserResponse> result = await handler.Handle(new CreateUserCommand(
            "new@example.com", "  TEST-USER  ", "New", "User", "Password123!",
            WellKnownRoles.AdministratorId, UserAssignmentScopeType.Enterprise, null), CancellationToken.None);

        result.Error.ShouldBe(UserErrors.UsernameNotUnique);
        (await context.Users.CountAsync()).ShouldBe(1);
    }

    // RESOLUTION-082 / conflict #2 + C-9: provisioning is an admin.user.manage operation. A caller
    // holding only admin.role.manage must not be able to create a user, and the create path must
    // never consult admin.role.manage (no hidden role-management requirement).

    [Fact]
    public async Task Handle_WithUserManageOnlyInTargetScope_Should_CreateOneAssignment_AndNeverCheckRoleManage()
    {
        await using TestDbContext context = CreateDbContext();
        context.Roles.Add(Role.Create(WellKnownRoles.AdministratorId, "Admin", "مدير النظام", "Admin role"));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(WellKnownRoles.AdministratorId, ScopeType.Enterprise));
        await context.SaveChangesAsync();

        (CreateUserCommandHandler handler, IScopeAuthorizationService scopes, _) = CreateHandler(
            context, hasUserManage: true, userManageInTargetScope: true, hasRoleManage: false);

        Result<CreateUserResponse> result = await handler.Handle(new CreateUserCommand(
            "new@example.com", "new-user", "New", "User", "Password123!",
            WellKnownRoles.AdministratorId, UserAssignmentScopeType.Enterprise, null), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        (await context.Users.CountAsync()).ShouldBe(1);
        (await context.UserRoleScopes.CountAsync()).ShouldBe(1);
        (await context.UserRoleScopes.SingleAsync()).UserId.ShouldBe(result.Value.Id);
        await scopes.Received(1).HasPermissionInScopeAsync(
            Arg.Any<Guid>(), PermissionCodes.Users.Manage, ScopeType.Enterprise, Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
        await scopes.DidNotReceive().HasPermissionInScopeAsync(
            Arg.Any<Guid>(), PermissionCodes.Roles.Manage, Arg.Any<ScopeType>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true)]  // admin.role.manage only
    [InlineData(false)] // neither permission
    public async Task Handle_WithoutUserManage_Should_Reject_AndPersistNothing(bool hasRoleManage)
    {
        await using TestDbContext context = CreateDbContext();
        context.Roles.Add(Role.Create(WellKnownRoles.AdministratorId, "Admin", "مدير النظام", "Admin role"));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(WellKnownRoles.AdministratorId, ScopeType.Enterprise));
        await context.SaveChangesAsync();

        (CreateUserCommandHandler handler, IScopeAuthorizationService scopes, _) = CreateHandler(
            context, hasUserManage: false, userManageInTargetScope: true, hasRoleManage);

        Result<CreateUserResponse> result = await handler.Handle(new CreateUserCommand(
            "new@example.com", "new-user", "New", "User", "Password123!",
            WellKnownRoles.AdministratorId, UserAssignmentScopeType.Enterprise, null), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(UserErrors.AdministrationRequiresEnterpriseScope);
        (await context.Users.CountAsync()).ShouldBe(0);
        (await context.UserRoleScopes.CountAsync()).ShouldBe(0);
        await scopes.DidNotReceive().HasPermissionInScopeAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenTargetScopeIsNotUserManaged_Should_FailWithoutHalfCreatingUserOrZeroAssignment()
    {
        await using TestDbContext context = CreateDbContext();
        context.Roles.Add(Role.Create(WellKnownRoles.AdministratorId, "Admin", "مدير النظام", "Admin role"));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(WellKnownRoles.AdministratorId, ScopeType.Enterprise));
        await context.SaveChangesAsync();

        (CreateUserCommandHandler Handler, IScopeAuthorizationService Scopes, Guid ActorId) harness = CreateHandler(
            context, hasUserManage: true, userManageInTargetScope: false, hasRoleManage: false);

        Result<CreateUserResponse> result = await harness.Handler.Handle(new CreateUserCommand(
            "new@example.com", "new-user", "New", "User", "Password123!",
            WellKnownRoles.AdministratorId, UserAssignmentScopeType.Enterprise, null), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(UserRoleScopeErrors.AssignmentOutsideAdministratorScope);
        // Atomic provisioning: no user row without its role-scope row (D-SRS-01: no zero-assignment).
        (await context.Users.CountAsync()).ShouldBe(0);
        (await context.UserRoleScopes.CountAsync()).ShouldBe(0);
    }

    private static (CreateUserCommandHandler Handler, IScopeAuthorizationService Scopes, Guid ActorId) CreateHandler(
        TestDbContext context,
        bool hasUserManage,
        bool userManageInTargetScope,
        bool hasRoleManage)
    {
        var actorId = Guid.NewGuid();
        IScopeAuthorizationService scopes = Substitute.For<IScopeAuthorizationService>();
        scopes.HasPermissionAsync(actorId, PermissionCodes.Users.Manage, Arg.Any<CancellationToken>())
            .Returns(hasUserManage);
        scopes.HasPermissionAsync(actorId, PermissionCodes.Roles.Manage, Arg.Any<CancellationToken>())
            .Returns(hasRoleManage);
        scopes.GetUserAssignmentAsync(actorId, Arg.Any<CancellationToken>())
            .Returns(new UserAuthorizationAssignment(Guid.NewGuid(), actorId, Guid.NewGuid(), ScopeType.Enterprise, null));
        scopes.HasPermissionInScopeAsync(
                actorId, Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult(
                call.ArgAt<string>(1) == PermissionCodes.Users.Manage && userManageInTargetScope));

        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(actorId);
        IApplicationTransaction transaction = Substitute.For<IApplicationTransaction>();
        transaction.ExecuteAsync(
                Arg.Any<Func<CancellationToken, Task<Result<CreateUserResponse>>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Func<CancellationToken, Task<Result<CreateUserResponse>>>>(0)(
                call.ArgAt<CancellationToken>(1)));
        IApplicationLock applicationLock = Substitute.For<IApplicationLock>();
        applicationLock.AcquireAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        IPasswordHasher passwordHasher = Substitute.For<IPasswordHasher>();
        passwordHasher.Hash(Arg.Any<string>()).Returns("hash");

        return (
            new CreateUserCommandHandler(context, transaction, applicationLock, userContext, scopes, passwordHasher),
            scopes,
            actorId);
    }
}
