using SharedKernel;

namespace Domain.Permissions;

public static class PermissionErrors
{
    public static Error NotFound(Guid permissionId) => Error.NotFound(
        "Permissions.NotFound",
        $"لم يتم العثور على الصلاحية بالمعرّف '{permissionId}'");
}
