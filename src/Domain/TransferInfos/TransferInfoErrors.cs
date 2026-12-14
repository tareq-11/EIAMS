using SharedKernel;

namespace Domain.TransferInfos;

public static class TransferInfoErrors
{
    public static Error Required(Guid documentId) => Error.Problem(
        "TransferInfos.Required",
        "معلومات وجهة التحويل مطلوبة قبل إمكانية تقديم المستند أو ترحيله.",
        new { document_id = documentId });

    public static Error WrongDocumentType(Guid documentId) => Error.Problem(
        "TransferInfos.WrongDocumentType",
        "لا يمكن إرفاق معلومات التحويل إلا بمستند تحويل.",
        new { document_id = documentId });

    public static Error DestinationSameAsSource(Guid documentId, Guid warehouseId) => Error.Problem(
        "TransferInfos.DestinationSameAsSource",
        "يجب أن تختلف وجهة التحويل عن المستودع المصدر.",
        new { document_id = documentId, warehouse_id = warehouseId });

    public static readonly Error DestinationRequired = Error.Problem(
        "TransferInfos.DestinationRequired",
        "DestinationWarehouseId مطلوب.");

    public static readonly Error TransferReasonInvalid = Error.Problem(
        "TransferInfos.TransferReasonInvalid",
        "سبب التحويل مطلوب ويجب ألا يتجاوز 200 حرف.");

    /// <summary>
    /// R11 (decision D-RAE-01): individual asset transfer between warehouses is deferred to v2, so a
    /// Transfer document may not carry an Asset line at all.
    /// </summary>
    public static Error AssetLineNotSupported(Guid documentId) => Error.Problem(
        "TransferInfos.AssetLineNotSupported",
        "لا يمكن لمستند التحويل أن يتضمن بند أصل.",
        new { document_id = documentId });
}

