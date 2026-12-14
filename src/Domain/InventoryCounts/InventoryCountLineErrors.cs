using SharedKernel;

namespace Domain.InventoryCounts;

public static class InventoryCountLineErrors
{
    public static Error NotFound(Guid lineId) => Error.NotFound("InventoryCountLines.NotFound", "لم يتم العثور على بند الجرد.", new { line_id = lineId });
    public static readonly Error IdentityRequired = Error.Problem("InventoryCountLines.IdentityRequired", "قيم معرّفات بند الجرد مطلوبة.");
    public static readonly Error QuantityInvalid = Error.Problem("InventoryCountLines.QuantityInvalid", "يجب أن تكون كميات الجرد قيم decimal(18,3) غير سالبة.");
    public static readonly Error AssetQuantityInvalid = Error.Problem("InventoryCountLines.AssetQuantityInvalid", "يجب أن تكون كمية جرد الأصل صفرًا أو واحدًا.");
    public static readonly Error ActualRequired = Error.Problem("InventoryCountLines.ActualRequired", "لم يتم إدخال الكمية الفعلية.");
    public static readonly Error VarianceReasonRequired = Error.Problem("InventoryCountLines.VarianceReasonRequired", "يتطلب الفرق غير الصفري سببًا.");
    public static readonly Error VarianceReasonTooLong = Error.Problem("InventoryCountLines.VarianceReasonTooLong", "لا يمكن أن يتجاوز سبب الفرق 200 حرف.");
}
