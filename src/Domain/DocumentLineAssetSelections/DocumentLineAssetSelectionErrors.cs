using SharedKernel;

namespace Domain.DocumentLineAssetSelections;

public static class DocumentLineAssetSelectionErrors
{
    public static readonly Error IdentityRequired = Error.Problem("DocumentLineAssetSelections.IdentityRequired", "مطلوب قيم معرّفات اختيار الأصل.");
    public static Error NotFound(Guid documentLineId, Guid assetId) => Error.NotFound("DocumentLineAssetSelections.NotFound", "لم يتم العثور على اختيار الأصل.", new { document_line_id = documentLineId, asset_id = assetId });
    public static Error Duplicate(Guid documentId, Guid assetId) => Error.Conflict("DocumentLineAssetSelections.Duplicate", "الأصل محدد مسبقاً في هذا المستند.", new { document_id = documentId, asset_id = assetId });
    public static Error CountMismatch(Guid lineId, decimal expected, int actual) => Error.Problem("DocumentLineAssetSelections.CountMismatch", "يجب أن يطابق عدد الأصول المحددة كمية بند الأصل.", new { line_id = lineId, expected_quantity = expected, actual_count = actual });
    public static Error AssetNotForLineMaterial(Guid assetId, Guid lineId) => Error.Problem("DocumentLineAssetSelections.AssetNotForLineMaterial", "مادة الأصل المحدد لا تطابق بند المستند.", new { asset_id = assetId, line_id = lineId });
    public static Error AssetNotInSourceWarehouse(Guid assetId, Guid warehouseId) => Error.Problem("DocumentLineAssetSelections.AssetNotInSourceWarehouse", "الأصل المحدد ليس في مستودع مصدر المستند.", new { asset_id = assetId, warehouse_id = warehouseId });
    public static Error AssetNotInStock(Guid assetId) => Error.Conflict("DocumentLineAssetSelections.AssetNotInStock", "الأصل المحدد ليس في المخزون حالياً.", new { asset_id = assetId });
    public static Error UnsupportedDocumentType(Guid documentId) => Error.Problem("DocumentLineAssetSelections.UnsupportedDocumentType", "اختيار الأصول مدعوم فقط لمستندات الصرف والإرجاع والتحويل.", new { document_id = documentId });
    public static Error UnsupportedLineType(Guid lineId) => Error.Problem("DocumentLineAssetSelections.UnsupportedLineType", "يتطلب اختيار الأصول بند مستند من نوع الأصل.", new { line_id = lineId });
    public static Error ActiveCustodyMismatch(Guid assetId, Guid issueDocumentId) => Error.Problem("DocumentLineAssetSelections.ActiveCustodyMismatch", "الأصل المحدد ليس لديه العهدة النشطة المطلوبة.", new { asset_id = assetId, issue_document_id = issueDocumentId });
    public static Error LineHasSelections(Guid lineId) => Error.Problem("DocumentLineAssetSelections.LineHasSelections", "أزل الأصول المحددة قبل إزالة بند المستند.", new { line_id = lineId });
}
