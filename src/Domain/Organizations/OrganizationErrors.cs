using SharedKernel;

namespace Domain.Organizations;

public static class OrganizationErrors
{
    public static Error NotFound(Guid organizationId) => Error.NotFound(
        "Organizations.NotFound",
        $"لم يتم العثور على الجهة بالمعرّف '{organizationId}'");

    public static readonly Error CodeNotUnique = Error.Conflict(
        "Organizations.CodeNotUnique",
        "رمز الجهة المقدم غير فريد");

    public static readonly Error Forbidden = Error.Forbidden(
        "Organizations.Forbidden",
        "لا تملك صلاحية إدارة الجهات.");
}
