using System.Reflection;
using Application.Abstractions.Authorization;
using Microsoft.AspNetCore.Authorization;
using Shouldly;
using Web.Api.Infrastructure;

namespace ArchitectureTests;

/// <summary>
/// RESOLUTION-082 pins the controller-level split: user provisioning and role-scope replacement are
/// admin.user.manage operations; role metadata stays admin.role.manage. Guards the declarative gate
/// that the handler-level unit tests cannot see.
/// </summary>
public sealed class AdminAuthorizationSeparationTests : BaseTest
{
    [Fact]
    public void User_Create_And_RoleScope_Replace_Should_Require_AdminUserManage()
    {
        AssertSinglePermission(
            "Web.Api.Controllers.Users.CreateUserController",
            PermissionCodes.Users.Manage);

        AssertSinglePermission(
            "Web.Api.Controllers.UserRoleScopes.ReplaceAssignmentController",
            PermissionCodes.Users.Manage);
    }

    [Fact]
    public void Role_Metadata_Writes_Should_Still_Require_AdminRoleManage()
    {
        AssertSinglePermission("Web.Api.Controllers.Roles.CreateRoleController", PermissionCodes.Roles.Manage);
        AssertSinglePermission("Web.Api.Controllers.Roles.UpdateRoleController", PermissionCodes.Roles.Manage);
        AssertSinglePermission(
            "Web.Api.Controllers.Roles.ReplaceRolePermissionsController",
            PermissionCodes.Roles.Manage);
    }

    private static void AssertSinglePermission(string controllerFullName, string expectedPermission)
    {
        Type controller = PresentationAssembly.GetType(controllerFullName)
            ?? throw new InvalidOperationException($"Controller not found: {controllerFullName}");

        MethodInfo[] actions = controller
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName)
            .ToArray();
        HasPermissionAttribute[] attributes = actions
            .SelectMany(method => method.GetCustomAttributes<HasPermissionAttribute>(true))
            .Concat(controller.GetCustomAttributes<HasPermissionAttribute>(true))
            .ToArray();
        attributes.Length.ShouldBe(1, $"{controllerFullName} must declare exactly one [HasPermission]");
        attributes[0].Policy.ShouldBe(expectedPermission);
    }
}
