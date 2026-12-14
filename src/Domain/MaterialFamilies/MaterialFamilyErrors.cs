using SharedKernel;

namespace Domain.MaterialFamilies;

public static class MaterialFamilyErrors
{
    public static Error NotFound(Guid familyId) => Error.NotFound(
        "MaterialFamilies.NotFound",
        $"لم يتم العثور على عائلة المادة بالمعرّف '{familyId}'");

    public static Error CategoryNotFound(Guid categoryId) => Error.NotFound(
        "MaterialFamilies.CategoryNotFound",
        $"لم يتم العثور على فئة المادة بالمعرّف '{categoryId}'");

    public static readonly Error Forbidden = Error.Forbidden(
        "MaterialFamilies.Forbidden",
        "لا تملك صلاحية إدارة عائلات المواد.");
}
