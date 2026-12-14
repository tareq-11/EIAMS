using SharedKernel;

namespace Domain.Materials;

public static class MaterialErrors
{
    public static Error NotFound(Guid materialId) => Error.NotFound(
        "Materials.NotFound",
        $"لم يتم العثور على المادة بالمعرّف '{materialId}'");

    public static readonly Error CodeNotUnique = Error.Conflict(
        "Materials.CodeNotUnique",
        "رمز المادة المقدم غير فريد");

    public static Error FamilyNotFound(Guid familyId) => Error.NotFound(
        "Materials.FamilyNotFound",
        $"لم يتم العثور على عائلة المادة بالمعرّف '{familyId}'");

    public static Error UnitNotFound(Guid unitId) => Error.NotFound(
        "Materials.UnitNotFound",
        $"لم يتم العثور على وحدة القياس بالمعرّف '{unitId}'");

    public static Error UnitNotActive(Guid unitId) => Error.Problem(
        "Materials.UnitNotActive",
        $"وحدة القياس بالمعرّف '{unitId}' غير نشطة.");

    public static readonly Error FamilyNotActive = Error.Problem(
        "Materials.FamilyNotActive",
        "يجب أن تكون عائلة المادة مفعّلة لتصنيف مادة تحتها");

    public static readonly Error CategoryNotActive = Error.Problem(
        "Materials.CategoryNotActive",
        "يجب أن تكون فئة المادة الخاصة بعائلة المادة مفعّلة");

    public static readonly Error DomainNotActive = Error.Problem(
        "Materials.DomainNotActive",
        "يجب أن يكون مجال المادة الخاص بفئة عائلة المادة مفعّلاً");

    public static readonly Error ConsumableMustBeQuantityTracked = Error.Problem(
        "Materials.ConsumableMustBeQuantityTracked",
        "يجب أن تستخدم المواد الاستهلاكية نوع التتبع Quantity");

    public static readonly Error AssetMustBeSerialTracked = Error.Problem(
        "Materials.AssetMustBeSerialTracked",
        "يجب أن تستخدم مواد الأصول نوع التتبع Serial");

    public static Error ClassificationLocked(Guid materialId) => Error.Conflict(
        "Materials.ClassificationLocked",
        $"المادة بالمعرّف '{materialId}' مستخدمة بالفعل في مستند تشغيلي، لذا لا يمكن تغيير نوعها ونوع تتبعها بعد الآن.",
        new { material_id = materialId });

    public static readonly Error Forbidden = Error.Forbidden(
        "Materials.Forbidden",
        "لا تملك صلاحية إدارة المواد.");

    public static readonly Error ArchivedIsTerminal = Error.Conflict(
        "Materials.ArchivedIsTerminal",
        "لا يمكن تفعيل المادة المؤرشفة أو إلغاء تفعيلها.");

    public static Error CatalogVersionMismatch(Guid materialId, int expectedVersion, int? currentVersion) =>
        Error.Conflict(
            "Materials.CatalogVersionMismatch",
            currentVersion is null
                ? $"تم تعديل المادة بالمعرّف '{materialId}' أو إزالتها بواسطة طلب آخر. كان إصدار الكتالوج المتوقع {expectedVersion}. حدّث وحاول مرة أخرى."
                : $"تم تعديل المادة بالمعرّف '{materialId}' بواسطة طلب آخر. كان إصدار الكتالوج المتوقع {expectedVersion} لكن تم العثور على {currentVersion.Value}. حدّث وحاول مرة أخرى.",
            new { material_id = materialId, expected_catalog_version = expectedVersion, current_catalog_version = currentVersion });
}
