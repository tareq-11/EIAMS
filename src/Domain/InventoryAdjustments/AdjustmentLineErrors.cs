using SharedKernel;

namespace Domain.InventoryAdjustments;

public static class AdjustmentLineErrors
{
    public static Error NotFound(Guid lineId) => Error.NotFound("AdjustmentLines.NotFound", "لم يتم العثور على بند التسوية.", new { line_id = lineId });
    public static readonly Error IdentityRequired = Error.Problem("AdjustmentLines.IdentityRequired", "مطلوب قيم معرّفات بنود التسوية.");
    public static readonly Error DifferenceInvalid = Error.Problem("AdjustmentLines.DifferenceInvalid", "يجب أن يتناسب الفرق مع decimal(18,3).");
    public static readonly Error ZeroDifference = Error.Problem("AdjustmentLines.ZeroDifference", "لا يمكن أن يكون فرق تسوية الكمية صفراً.");
    public static readonly Error ReasonRequired = Error.Problem("AdjustmentLines.ReasonRequired", "مطلوب سبب بند التسوية.");
    public static readonly Error ReasonTooLong = Error.Problem("AdjustmentLines.ReasonTooLong", "لا يمكن أن يتجاوز سبب بند التسوية 200 حرف.");
    public static readonly Error AssetQuantityAdjustmentNotSupported = Error.Problem("AdjustmentLines.AssetQuantityAdjustmentNotSupported", "لا يمكن تصحيح كميات الأصول بتسوية كمية عادية.");
    public static readonly Error DifferenceMustMatchDocumentLine = Error.Problem("AdjustmentLines.DifferenceMustMatchDocumentLine", "يجب أن يطابق الفرق الموقّع المطلق الكمية الأساسية لبند المستند.");
    public static Error MustUseDedicatedEndpoint(Guid lineId) => Error.Conflict(
        "AdjustmentLines.DedicatedEndpointRequired",
        "يجب تغيير بنود التسوية عبر نقطة نهاية بند تسوية الجرد.",
        new { line_id = lineId });
    public static Error Duplicate(Guid documentId, Guid materialId) => Error.Conflict(
        "AdjustmentLines.Duplicate",
        "يوجد بند تسوية لهذه المادة في المستند مسبقًا.",
        new { document_id = documentId, material_id = materialId });
}
