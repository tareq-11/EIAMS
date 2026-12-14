using SharedKernel;

namespace Domain.ReturnInfos;

public static class ReturnInfoErrors
{
    public static Error Required(Guid documentId) => Error.Problem(
        "ReturnInfos.Required",
        "معلومات الإرجاع مطلوبة قبل تقديم المستند أو ترحيله.",
        new { document_id = documentId });

    public static Error WrongDocumentType(Guid documentId) => Error.Problem(
        "ReturnInfos.WrongDocumentType",
        "لا يمكن إرفاق معلومات الإرجاع إلا بمستند إرجاع.",
        new { document_id = documentId });

    public static readonly Error OriginalIssueRequired = Error.Problem(
        "ReturnInfos.OriginalIssueRequired",
        "مستند الصرف الأصلي مطلوب.");

    public static readonly Error ReturnReasonInvalid = Error.Problem(
        "ReturnInfos.ReturnReasonInvalid",
        "سبب الإرجاع مطلوب ويجب ألا يتجاوز 200 حرف.");

    public static Error OriginalIssueInvalid(Guid originalIssueDocumentId) => Error.Problem(
        "ReturnInfos.OriginalIssueInvalid",
        "يجب أن يكون مستند الصرف الأصلي مستند صرف مُرحّلاً صالحاً.",
        new { original_issue_document_id = originalIssueDocumentId });

    public static Error WrongWarehouse(Guid documentId, Guid warehouseId) => Error.Problem(
        "ReturnInfos.WrongWarehouse",
        "يجب أن يطابق مستودع مستند الإرجاع مستودع الصرف الأصلي.",
        new { document_id = documentId, warehouse_id = warehouseId });

    public static Error DurableAllocationNotFound(Guid materialId, Guid issueDocumentId) => Error.Problem(
        "ReturnInfos.DurableAllocationNotFound",
        "لم يتم العثور على تخصيص عهدة دائمة نشط لهذه المادة في مستند الصرف الأصلي.",
        new { material_id = materialId, issue_document_id = issueDocumentId });

    public static Error ReturnQuantityExceedsActive(decimal requested, decimal active) => Error.Problem(
        "ReturnInfos.ReturnQuantityExceedsActive",
        $"تتجاوز كمية الإرجاع المطلوبة '{requested}' كمية التخصيص الدائم النشط '{active}'.",
        new { requested_quantity = requested, active_quantity = active });

    public static Error TrackedUnitNotFound(Guid materialId, Guid issueDocumentId) => Error.Problem(
        "ReturnInfos.TrackedUnitNotFound",
        "لم يتم العثور على وحدة دائمة مُتعقبة نشطة لهذه المادة في مستند الصرف الأصلي.",
        new { material_id = materialId, issue_document_id = issueDocumentId });
}
