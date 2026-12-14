using SharedKernel;

namespace Domain.Sites;

public static class SiteErrors
{
    public static readonly Error GovernorateCodeInvalid = Error.Problem(
        "Sites.GovernorateCodeInvalid",
        "يجب أن يحتوي رمز المحافظة على A-Z أو أرقام أو شرطة سفلية أو واصلة فقط، وألا يتجاوز 20 حرفاً.");

    public static Error NotFound(Guid siteId) => Error.NotFound(
        "Sites.NotFound",
        $"لم يتم العثور على الموقع بالمعرّف '{siteId}'");

    public static readonly Error CodeNotUnique = Error.Conflict(
        "Sites.CodeNotUnique",
        "رمز الموقع المقدم غير فريد");

    public static Error OrganizationNotFound(Guid organizationId) => Error.NotFound(
        "Sites.OrganizationNotFound",
        $"لم يتم العثور على الجهة بالمعرّف '{organizationId}'");

    public static readonly Error Forbidden = Error.Forbidden(
        "Sites.Forbidden",
        "لا تملك صلاحية إدارة المواقع.");
}
