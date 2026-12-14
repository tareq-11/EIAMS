using SharedKernel;

namespace Domain.ReceivingInfos;

public static class ReceivingInfoErrors
{
    public static Error Required(Guid documentId) => Error.Problem(
        "ReceivingInfo.Required",
        "معلومات الاستلام مطلوبة قبل تقديم المستند أو ترحيله.",
        new { document_id = documentId });

    public static Error WrongDocumentType(Guid documentId) => Error.Problem(
        "ReceivingInfo.WrongDocumentType",
        "لا يمكن إرفاق معلومات الاستلام إلا بمستند استلام.",
        new { document_id = documentId });

    public static readonly Error SupplierRefInvalid = Error.Problem(
        "ReceivingInfo.SupplierRefInvalid",
        "مرجع المورّد مطلوب ويجب ألا يتجاوز 200 حرف.");

    public static readonly Error SupplierInvoiceRefTooLong = Error.Problem(
        "ReceivingInfo.SupplierInvoiceRefTooLong",
        "يجب ألا يتجاوز مرجع فاتورة المورّد 100 حرف.");

    public static readonly Error ReceivingTypeInvalid = Error.Problem(
        "ReceivingInfo.ReceivingTypeInvalid",
        "يجب أن يكون نوع الاستلام مورّداً. وتستخدم التحويلات والمرتجعات مسارات مستندات خاصة بها.");
}
