using SharedKernel;

namespace Domain.InventoryCounts;

public static class InventoryCountErrors
{
    public static Error NotFound(Guid countId) => Error.NotFound("InventoryCounts.NotFound", "لم يتم العثور على الجرد.", new { count_id = countId });
    public static readonly Error Forbidden = Error.Forbidden("InventoryCounts.Forbidden", "المتصل غير مخوّل بتنفيذ عملية الجرد هذه.");
    public static readonly Error IdentityRequired = Error.Problem("InventoryCounts.IdentityRequired", "قيم معرّفات الجرد مطلوبة.");
    public static readonly Error InvalidType = Error.Problem("InventoryCounts.InvalidType", "نوع الجرد غير صالح.");
    public static readonly Error InvalidScope = Error.Problem("InventoryCounts.InvalidScope", "نطاق الجرد غير صالح.");
    public static readonly Error InvalidFreezePolicy = Error.Problem("InventoryCounts.InvalidFreezePolicy", "سياسة تجميد الجرد غير صالحة.");
    public static readonly Error FreezePolicyReasonRequired = Error.Problem(
        "InventoryCounts.FreezePolicyReasonRequired",
        "تتطلب سياسة التجميد هذه ذكر سبب واضح غير فارغ عند تخطيط الجرد.");
    public static readonly Error FreezePolicyReasonNotAllowed = Error.Problem(
        "InventoryCounts.FreezePolicyReasonNotAllowed",
        "لا يجوز إرفاق سبب بسياسة التجميد المرن (SoftFreeze).");
    public static Error FreezePolicyNotMutable(Guid countId, Domain.Common.InventoryCountStatus current) => Error.Problem(
        "InventoryCounts.FreezePolicyNotMutable",
        "لا يمكن تغيير سياسة التجميد إلا أثناء حالة الجرد المخطط (Planned).",
        new { count_id = countId, current_status = current.ToString() });
    public static readonly Error AbortReasonRequired = Error.Problem(
        "InventoryCounts.AbortReasonRequired",
        "إلغاء الجرد يتطلب ذكر سبب غير فارغ.");
    public static readonly Error ReasonTooLong = Error.Problem(
        "InventoryCounts.ReasonTooLong",
        "لا يمكن أن يتجاوز نص السبب 500 حرف.");
    /// <summary>
    /// A9: a variance on an asset-tracked material cannot be settled through a quantity
    /// adjustment document (the balance row of an asset is always 0 or 1 and asset movements
    /// settle it instead). The refusal is dedicated so the caller is never answered with the
    /// misleading SnapshotEmpty code.
    /// </summary>
    public static readonly Error AssetVarianceNotSettleable = Error.Problem(
        "InventoryCounts.AssetVarianceNotSettleable",
        "فروقات المواد المتتبعة كأصول لا تُسوّى عبر سند تسوية كميات؛ عالجها عبر حركة الأصول المعتمدة.");
    public static readonly Error ScopeReferenceInvalid = Error.Problem("InventoryCounts.ScopeReferenceInvalid", "مرجع النطاق لا يطابق نوع النطاق المحدد.");
    public static Error InvalidTransition(Guid countId, Domain.Common.InventoryCountStatus current, Domain.Common.InventoryCountStatus target) => Error.Problem("InventoryCounts.InvalidTransition", "لا يمكن نقل الجرد إلى الحالة المطلوبة.", new { count_id = countId, current_status = current.ToString(), target_status = target.ToString() });
    public static Error RowVersionMismatch(Guid countId, int expected, int? current) => Error.Conflict("InventoryCounts.RowVersionMismatch", "تم تعديل الجرد بواسطة طلب آخر.", new { count_id = countId, expected_row_version = expected, current_row_version = current });
    public static Error AnotherCountInProgress(Guid warehouseId) => Error.Conflict("InventoryCounts.AnotherCountInProgress", "يوجد جرد آخر قيد التنفيذ لهذا المستودع مسبقًا.", new { warehouse_id = warehouseId });
    public static Error SnapshotEmpty(Guid countId) => Error.Problem("InventoryCounts.SnapshotEmpty", "لا تحتوي لقطة الجرد على أي بنود.", new { count_id = countId });
    public static Error ActualsIncomplete(Guid countId) => Error.Problem("InventoryCounts.ActualsIncomplete", "يجب أن يكون لكل بند جرد كمية فعلية قبل الإكمال.", new { count_id = countId });
    public static Error VarianceReasonsRequired(Guid countId) => Error.Problem("InventoryCounts.VarianceReasonsRequired", "يتطلب كل انحراف غير صفري سبباً قبل إكمال الجرد أو إغلاقه.", new { count_id = countId });
    public static Error PostingBlocked(Guid countId, Guid warehouseId) => Error.Conflict("InventoryCounts.PostingBlocked", "الترحيل محظور بسبب جرد تجميد صارم نشط.", new { count_id = countId, warehouse_id = warehouseId });
    public static readonly Error TimestampInvalid = Error.Problem("InventoryCounts.TimestampInvalid", "يجب أن تكون الطوابع الزمنية لانتقالات الجرد متسلسلة زمنياً.");
}
