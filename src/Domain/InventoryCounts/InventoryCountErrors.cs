using SharedKernel;

namespace Domain.InventoryCounts;

public static class InventoryCountErrors
{
    public static Error NotFound(Guid countId) => Error.NotFound("InventoryCounts.NotFound", "Inventory count was not found.", new { count_id = countId });
    public static readonly Error Forbidden = Error.Forbidden("InventoryCounts.Forbidden", "The caller is not authorized to perform this inventory count operation.");
    public static readonly Error IdentityRequired = Error.Problem("InventoryCounts.IdentityRequired", "Inventory count identity values are required.");
    public static readonly Error InvalidType = Error.Problem("InventoryCounts.InvalidType", "Inventory count type is invalid.");
    public static readonly Error InvalidScope = Error.Problem("InventoryCounts.InvalidScope", "Inventory count scope is invalid.");
    public static readonly Error InvalidFreezePolicy = Error.Problem("InventoryCounts.InvalidFreezePolicy", "Inventory freeze policy is invalid.");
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
    public static readonly Error ScopeReferenceInvalid = Error.Problem("InventoryCounts.ScopeReferenceInvalid", "The scope reference does not match the selected scope type.");
    public static Error InvalidTransition(Guid countId, Domain.Common.InventoryCountStatus current, Domain.Common.InventoryCountStatus target) => Error.Problem("InventoryCounts.InvalidTransition", "The inventory count cannot move to the requested state.", new { count_id = countId, current_status = current.ToString(), target_status = target.ToString() });
    public static Error RowVersionMismatch(Guid countId, int expected, int? current) => Error.Conflict("InventoryCounts.RowVersionMismatch", "The inventory count was modified by another request.", new { count_id = countId, expected_row_version = expected, current_row_version = current });
    public static Error AnotherCountInProgress(Guid warehouseId) => Error.Conflict("InventoryCounts.AnotherCountInProgress", "Another inventory count is already in progress for this warehouse.", new { warehouse_id = warehouseId });
    public static Error SnapshotEmpty(Guid countId) => Error.Problem("InventoryCounts.SnapshotEmpty", "The inventory count snapshot has no lines.", new { count_id = countId });
    public static Error ActualsIncomplete(Guid countId) => Error.Problem("InventoryCounts.ActualsIncomplete", "Every count line must have an actual quantity before completion.", new { count_id = countId });
    public static Error VarianceReasonsRequired(Guid countId) => Error.Problem("InventoryCounts.VarianceReasonsRequired", "Every non-zero variance requires a reason before the count is completed or closed.", new { count_id = countId });
    public static Error PostingBlocked(Guid countId, Guid warehouseId) => Error.Conflict("InventoryCounts.PostingBlocked", "Posting is blocked by an active hard-freeze inventory count.", new { count_id = countId, warehouse_id = warehouseId });
    public static readonly Error TimestampInvalid = Error.Problem("InventoryCounts.TimestampInvalid", "Inventory count transition timestamps must be chronological.");
}
