using SharedKernel;

namespace Domain.DurableCustodyAllocations;

public static class DurableCustodyAllocationErrors
{
    public static Error NotFound(Guid id) =>
        Error.NotFound("DURABLE_CUSTODY_ALLOCATION_NOT_FOUND", $"لم يتم العثور على تخصيص العهدة الدائمة بالمعرّف '{id}'.");

    public static Error IdentityRequired =>
        Error.Problem("DURABLE_CUSTODY_ALLOCATION_IDENTITY_REQUIRED", "مطلوب معرّف التخصيص والمادة والحائز.");

    public static Error QuantityMustBePositive =>
        Error.Problem("DURABLE_CUSTODY_ALLOCATION_QUANTITY_MUST_BE_POSITIVE", "يجب أن تكون الكمية موجبة.");

    public static Error InvalidQuantity => QuantityMustBePositive;

    public static Error ReturnQuantityExceedsActive(decimal requested, decimal active) =>
        Error.Problem(
            "DURABLE_CUSTODY_ALLOCATION_RETURN_EXCEEDS_ACTIVE",
            $"تتجاوز كمية الإرجاع '{requested}' الكمية المخصصة النشطة '{active}'.");

    public static Error NotActive =>
        Error.Conflict("DURABLE_CUSTODY_ALLOCATION_NOT_ACTIVE", "تخصيص العهدة الدائمة مُرجع بالكامل بالفعل أو غير نشط.");

    public static Error ReturnDocumentRequired =>
        Error.Problem("DURABLE_CUSTODY_ALLOCATION_RETURN_DOCUMENT_REQUIRED", "معرّف مستند الإرجاع مطلوب.");

    public static Error HolderTypeInvalid =>
        Error.Problem("DURABLE_CUSTODY_ALLOCATION_HOLDER_TYPE_INVALID", "نوع الحامل غير صالح.");

    public static Error CustodyKindInvalid =>
        Error.Problem("DURABLE_CUSTODY_ALLOCATION_CUSTODY_KIND_INVALID", "نوع العهدة غير صالح.");

    public static Error PersonalRequiresEmployee =>
        Error.Problem("DURABLE_CUSTODY_ALLOCATION_PERSONAL_REQUIRES_EMPLOYEE", "العهدة الشخصية تتطلب حاملاً من الموظفين.");

    public static Error OperationalRequiresNonEmployee =>
        Error.Problem("DURABLE_CUSTODY_ALLOCATION_OPERATIONAL_REQUIRES_NON_EMPLOYEE", "لا يمكن إسناد العهدة التشغيلية مباشرةً إلى موظف فردي.");
}
