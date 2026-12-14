using SharedKernel;

namespace Domain.MaterialDomains;

public static class MaterialDomainErrors
{
    public static Error NotFound(Guid materialDomainId) => Error.NotFound(
        "MaterialDomains.NotFound",
        $"لم يتم العثور على مجال المادة بالمعرّف '{materialDomainId}'");

    public static readonly Error CodeNotUnique = Error.Conflict(
        "MaterialDomains.CodeNotUnique",
        "رمز مجال المادة المقدم غير فريد");

    public static readonly Error Forbidden = Error.Forbidden(
        "MaterialDomains.Forbidden",
        "لا تملك صلاحية إدارة مجالات المواد.");
}
