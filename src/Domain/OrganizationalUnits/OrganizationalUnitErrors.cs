using SharedKernel;

namespace Domain.OrganizationalUnits;

public static class OrganizationalUnitErrors
{
    public static Error NotFound(Guid organizationalUnitId) => Error.NotFound(
        "OrganizationalUnits.NotFound",
        $"لم يتم العثور على الوحدة التنظيمية بالمعرّف '{organizationalUnitId}'");

    public static Error SiteNotFound(Guid siteId) => Error.NotFound(
        "OrganizationalUnits.SiteNotFound",
        $"لم يتم العثور على الموقع بالمعرّف '{siteId}'");

    public static Error ParentNotFound(Guid parentId) => Error.NotFound(
        "OrganizationalUnits.ParentNotFound",
        $"لم يتم العثور على الوحدة التنظيمية الأصلية بالمعرّف '{parentId}'");

    public static Error ParentInDifferentSite(Guid parentId) => Error.Problem(
        "OrganizationalUnits.ParentInDifferentSite",
        $"تنتمي الوحدة التنظيمية الأصلية بالمعرّف '{parentId}' إلى موقع مختلف");

    public static Error ParentInactive(Guid parentId) => Error.Conflict(
        "OrganizationalUnits.ParentInactive",
        $"الوحدة التنظيمية الأصلية بالمعرّف '{parentId}' غير مفعّلة؛ فعّل الوحدة الأصلية أولاً.");

    public static Error ParentNotActiveForReactivate(Guid organizationalUnitId) => Error.Conflict(
        "OrganizationalUnits.ParentNotActiveForReactivate",
        $"لا يمكن إعادة تفعيل الوحدة التنظيمية بالمعرّف '{organizationalUnitId}' لأن أحد أسلافها غير مفعّل؛ فعّل الوحدة الأصلية أولاً.");

    public static Error CodeConflictOnReactivate(string code) => Error.Conflict(
        "OrganizationalUnits.CodeConflictOnReactivate",
        $"رمز الوحدة التنظيمية '{code}' يتعارض مع وحدة مفعّلة أخرى في هذا الموقع بعد إعادة التفعيل.");

    public static Error EmployeeBlocksDeactivate(Guid organizationalUnitId) => Error.Conflict(
        "OrganizationalUnits.EmployeeBlocksDeactivate",
        $"الوحدة التنظيمية بالمعرّف '{organizationalUnitId}' أو أحد فروعها التابعة لها موظفون معيّنون ولا يمكن إلغاء تفعيلها.");

    public static Error CodeNotUnique(string code) => Error.Conflict(
        "OrganizationalUnits.CodeNotUnique",
        $"رمز الوحدة التنظيمية '{code}' مستخدم بالفعل بواسطة وحدة مفعّلة في هذا الموقع");

    public static Error UnitTypeNotSupported(string unitType) => Error.Problem(
        "OrganizationalUnits.UnitTypeNotSupported",
        $"نوع الوحدة التنظيمية '{unitType}' ليس أحد أنواع الوحدات التنظيمية المعتمدة");

    public static Error ParentTypeNotHigher(OrganizationalUnitType parentType, OrganizationalUnitType unitType) => Error.Problem(
        "OrganizationalUnits.ParentTypeNotHigher",
        $"يجب أن يكون نوع الوحدة التنظيمية الأصلية '{OrganizationalUnitTypes.ToArabic(parentType)}' أعلى من نوع الوحدة التنظيمية '{OrganizationalUnitTypes.ToArabic(unitType)}'");

    public static Error TypeChangeNotCompatible(OrganizationalUnitType unitType, OrganizationalUnitType childType) => Error.Problem(
        "OrganizationalUnits.TypeChangeNotCompatible",
        $"نوع الوحدة التنظيمية '{OrganizationalUnitTypes.ToArabic(unitType)}' غير متوافق مع نوع الوحدة التنظيمية الفرعية المباشرة '{OrganizationalUnitTypes.ToArabic(childType)}'");

    public static readonly Error Forbidden = Error.Forbidden(
        "OrganizationalUnits.Forbidden",
        "لا تملك صلاحية إدارة الوحدات التنظيمية في هذا الموقع.");
}
