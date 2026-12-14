using SharedKernel;

namespace Domain.Assets;

public static class AssetErrors
{
    public static Error NotFound(Guid assetId) => Error.NotFound(
        "Assets.NotFound",
        "لم يتم العثور على الأصل.",
        new { asset_id = assetId });

    public static readonly Error AssetNumberInvalid = Error.Problem(
        "Assets.AssetNumberInvalid",
        "مطلوب رقم الأصل وألا يتجاوز 100 حرف.");

    public static readonly Error SerialNumberTooLong = Error.Problem(
        "Assets.SerialNumberTooLong",
        "يجب ألا يتجاوز الرقم التسلسلي 200 حرف.");

    public static readonly Error WarrantyBeforeAcquisition = Error.Problem(
        "Assets.WarrantyBeforeAcquisition",
        "لا يمكن أن يكون انتهاء الضمان أبكر من تاريخ الاقتناء.");

    public static Error DuplicateAssetNumber(string assetNumber) => Error.Conflict(
        "Assets.DuplicateAssetNumber",
        $"رقم الأصل '{assetNumber}' مستخدم مسبقاً.",
        new { asset_number = assetNumber });

    public static Error ReversalBlocked(Guid documentId) => Error.Conflict(
        "Assets.ReversalBlocked",
        "لدى الأصول التي أنشأها هذا المستند استخدام لاحق مسبقًا ولا يمكن إزالتها.",
        new { document_id = documentId });

    public static Error RegistrationCancelled(Guid assetId) => Error.Conflict(
        "Assets.RegistrationCancelled",
        "أُلغي تسجيل هذا الأصل ولا يجوز استخدامه في العمليات؛ لإعادة إدخال الجهاز نفسه، سجّله برقم أصل داخلي جديد.",
        new { asset_id = assetId });

    public static readonly Error WarehouseIdRequired = Error.Problem(
        "Assets.WarehouseIdRequired",
        "مطلوب مستودع وجهة غير فارغ لنقل الأصل.");
}
