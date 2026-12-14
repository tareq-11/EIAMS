using SharedKernel;

namespace Domain.InventoryAdjustments;

public static class DisposalErrors
{
    public static Error AssetAlreadyDisposed(Guid assetId) => Error.Conflict("Disposals.AssetAlreadyDisposed", "الأصل مستبعد مسبقاً ودورة حياته نهائية.", new { asset_id = assetId });
    public static Error AssetStateChanged(Guid assetId) => Error.Conflict("Disposals.AssetStateChanged", "تغيّرت حالة الأصل قبل ترحيل الإعدام.", new { asset_id = assetId });
    public static Error UnsupportedState(Guid assetId) => Error.Problem("Disposals.UnsupportedState", "يمكن التخلص من الأصل الموجود في المخزون أو المُسند بعهدة نشطة فقط.", new { asset_id = assetId });
    public static Error AlreadyPending(Guid assetId) => Error.Conflict("Disposals.AlreadyPending", "الأصل محجوز مسبقاً بمستند إعدام نشط آخر.", new { asset_id = assetId });

    /// <summary>
    /// D-ADJ-01 (rule R8): a Disposal adjustment carries exactly one asset-backed line.
    /// </summary>
    public static Error SingleAssetRequired(int assetCount) => Error.Problem(
        "Disposals.SingleAssetRequired",
        "يجب أن تتضمن تسوية الإتلاف أصلًا واحدًا بالضبط.",
        new { asset_count = assetCount });
}
