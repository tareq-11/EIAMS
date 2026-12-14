using SharedKernel;

namespace Domain.Roles;

public static class RolePermissionErrors
{
    public static readonly Error AlreadyAssigned = Error.Conflict(
        "RolePermissions.AlreadyAssigned",
        "الصلاحية معيّنة بالفعل للدور");

    public static readonly Error NotAssigned = Error.NotFound(
        "RolePermissions.NotAssigned",
        "الصلاحية غير معيّنة للدور");
}
