using Application.Abstractions.Authorization;
using Application.Users;
using Domain.Common;
using Domain.Users;
using SharedKernel;

namespace Application.UnitTests.Users;

public sealed class UserAdministrationAuthorizationTests
{
    private static readonly Guid ActorId = Guid.NewGuid();

    [Fact]
    public async Task EnsureEnterpriseAccessAsync_WithViewPermissionAndEnterpriseScope_ShouldSucceed()
    {
        IScopeAuthorizationService scopes = CreateScopes(hasPermission: true, ScopeType.Enterprise);

        Result result = await UserAdministrationAuthorization.EnsureEnterpriseAccessAsync(
            scopes, ActorId, PermissionCodes.Users.Access, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await scopes.Received(1).HasPermissionAsync(ActorId, "admin.user.view", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EnsureEnterpriseAccessAsync_WithManagePermissionAndEnterpriseScope_ShouldSucceed()
    {
        IScopeAuthorizationService scopes = CreateScopes(hasPermission: true, ScopeType.Enterprise);

        Result result = await UserAdministrationAuthorization.EnsureEnterpriseAccessAsync(
            scopes, ActorId, PermissionCodes.Users.Manage, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await scopes.Received(1).HasPermissionAsync(ActorId, "admin.user.manage", Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(ScopeType.Site)]
    [InlineData(ScopeType.Warehouse)]
    public async Task EnsureEnterpriseAccessAsync_WithNonEnterpriseScope_ShouldFail(ScopeType scopeType)
    {
        IScopeAuthorizationService scopes = CreateScopes(hasPermission: true, scopeType);

        Result result = await UserAdministrationAuthorization.EnsureEnterpriseAccessAsync(
            scopes, ActorId, PermissionCodes.Users.Access, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(UserErrors.AdministrationRequiresEnterpriseScope);
    }

    [Fact]
    public async Task EnsureEnterpriseAccessAsync_WithoutPermission_ShouldFail()
    {
        IScopeAuthorizationService scopes = CreateScopes(hasPermission: false, ScopeType.Enterprise);

        Result result = await UserAdministrationAuthorization.EnsureEnterpriseAccessAsync(
            scopes, ActorId, PermissionCodes.Users.Access, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(UserErrors.AdministrationRequiresEnterpriseScope);
    }

    private static IScopeAuthorizationService CreateScopes(bool hasPermission, ScopeType scopeType)
    {
        IScopeAuthorizationService scopes = Substitute.For<IScopeAuthorizationService>();
        scopes.HasPermissionAsync(ActorId, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(hasPermission);
        scopes.GetUserAssignmentAsync(ActorId, Arg.Any<CancellationToken>())
            .Returns(new UserAuthorizationAssignment(Guid.NewGuid(), ActorId, Guid.NewGuid(), scopeType, null));
        return scopes;
    }
}
