using SharedKernel;

namespace Domain.MaterialCategories;

public static class MaterialCategoryErrors
{
    public static Error NotFound(Guid categoryId) => Error.NotFound(
        "MaterialCategories.NotFound",
        $"لم يتم العثور على فئة المادة بالمعرّف '{categoryId}'");

    public static Error MaterialDomainNotFound(Guid materialDomainId) => Error.NotFound(
        "MaterialCategories.MaterialDomainNotFound",
        $"لم يتم العثور على مجال المادة بالمعرّف '{materialDomainId}'");

    public static Error ParentNotFound(Guid parentCategoryId) => Error.NotFound(
        "MaterialCategories.ParentNotFound",
        $"لم يتم العثور على الفئة الأصلية بالمعرّف '{parentCategoryId}'");

    public static Error ParentInDifferentDomain(Guid parentCategoryId) => Error.Problem(
        "MaterialCategories.ParentInDifferentDomain",
        $"تنتمي الفئة الأصلية بالمعرّف '{parentCategoryId}' إلى مجال مادة مختلف");

    public static readonly Error CircularParent = Error.Conflict(
        "MaterialCategories.CircularParent",
        "نقل التصنيف أسفل العنصر الأب المحدد سيؤدي إلى إنشاء شجرة تصنيفات دائرية");

    public static readonly Error Forbidden = Error.Forbidden(
        "MaterialCategories.Forbidden",
        "لا تملك صلاحية إدارة فئات المواد.");
}
