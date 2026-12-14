using SharedKernel;

namespace Domain.TrackedMaterialUnits;

public static class TrackedMaterialUnitErrors
{
    public static Error NotFound(Guid id) =>
        Error.NotFound("TRACKED_MATERIAL_UNIT_NOT_FOUND", $"لم يتم العثور على وحدة المادة المتتبعة '{id}'.");

    public static Error IdentityRequired =>
        Error.Problem("TRACKED_MATERIAL_UNIT_IDENTITY_REQUIRED", "مطلوب هوية الوحدة والمادة والحائز.");

    public static Error SerialNumberRequired =>
        Error.Problem("TRACKED_MATERIAL_UNIT_SERIAL_REQUIRED", "الرقم التسلسلي مطلوب.");

    public static Error NotActive =>
        Error.Conflict("TRACKED_MATERIAL_UNIT_NOT_ACTIVE", "وحدة المادة المتتبعة ليست مُصدَرة/نشطة حاليًا.");

    public static Error ReturnDocumentRequired =>
        Error.Problem("TRACKED_MATERIAL_UNIT_RETURN_DOCUMENT_REQUIRED", "معرّف مستند الإرجاع مطلوب لإرجاع وحدة.");

    public static Error CloseTimeInvalid =>
        Error.Problem("TRACKED_MATERIAL_UNIT_CLOSE_TIME_INVALID", "يجب أن يكون وقت الإرجاع بعد وقت الصرف.");

    public static Error HolderTypeInvalid =>
        Error.Problem("TRACKED_MATERIAL_UNIT_HOLDER_TYPE_INVALID", "نوع الحامل غير صالح.");

    public static Error CustodyKindInvalid =>
        Error.Problem("TRACKED_MATERIAL_UNIT_CUSTODY_KIND_INVALID", "نوع العهدة غير صالح.");

    public static Error PersonalRequiresEmployee =>
        Error.Problem("TRACKED_MATERIAL_UNIT_PERSONAL_REQUIRES_EMPLOYEE", "العهدة الشخصية تتطلب حاملاً من الموظفين.");

    public static Error OperationalRequiresNonEmployee =>
        Error.Problem("TRACKED_MATERIAL_UNIT_OPERATIONAL_REQUIRES_NON_EMPLOYEE", "لا يمكن إسناد العهدة التشغيلية مباشرةً إلى موظف فردي.");
}
