using SharedKernel;

namespace Domain.WarehouseDocuments;

public static class OpeningDocumentErrors
{
    public static Error CorrectionRequiresAdjustment(Guid documentId, Guid lineId) => Error.Problem(
        "OpeningDocuments.CorrectionRequiresAdjustment",
        "يجب تسجيل تصحيحات الافتتاح عبر مستند تسوية.",
        new { document_id = documentId, line_id = lineId });

    public static Error DuplicateMaterial(Guid documentId, Guid materialId) => Error.Problem(
        "OpeningDocuments.DuplicateMaterial",
        "يمكن أن يحتوي المستند الافتتاحي على المادة مرة واحدة فقط.",
        new { document_id = documentId, material_id = materialId });

    public static Error AlreadyInitialized(Guid warehouseId, Guid materialId) => Error.Conflict(
        "OpeningDocuments.AlreadyInitialized",
        "لدى هذا المستودع وهذه المادة سجل مخزون مسبقًا ولا يمكنهما تلقي رصيد افتتاحي أولي.",
        new { warehouse_id = warehouseId, material_id = materialId });

    /// <summary>
    /// The warehouse has already been initialized (with positive or zero stock) and cannot
    /// receive a new Initial Opening document. This is the warehouse-level gate that
    /// complements <see cref="AlreadyInitialized"/> at the (warehouse, material) level.
    /// </summary>
    public static Error WarehouseAlreadyInitialized(Guid warehouseId, DateOnly? asOfDate, bool? zeroStock) => Error.Conflict(
        "OpeningDocuments.WarehouseAlreadyInitialized",
        "أكمل هذا المستودع التهيئة مسبقًا. يجب أن تستخدم تصحيحات ما بعد الترحيل سير عمل التسوية.",
        new { warehouse_id = warehouseId, as_of_date = asOfDate, zero_stock = zeroStock });

    /// <summary>
    /// The opening document is missing the <c>opening_as_of_date</c> field required to record
    /// the cut-off date the inventory represents (PRD §6.4).
    /// </summary>
    public static Error OpeningAsOfDateRequired(Guid documentId) => Error.Problem(
        "OpeningDocuments.OpeningAsOfDateRequired",
        "يجب أن تعلن المستندات الافتتاحية عن تاريخ القطع الذي يمثل المخزون فعلياً.",
        new { document_id = documentId });

    /// <summary>
    /// The warehouse has not been granted the Opening capability for the material's domain
    /// (PRD §6.7, D-OPEN-02). The capability must be added before an Opening document can
    /// be posted.
    /// </summary>
    public static Error OpeningCapabilityNotGranted(Guid warehouseId, Guid materialId) => Error.Problem(
        "OpeningDocuments.OpeningCapabilityNotGranted",
        "لم يُمنح المستودع عملية الفتح لمجال هذه المادة. امنح قدرة الفتح قبل الترحيل.",
        new { warehouse_id = warehouseId, material_id = materialId });

    /// <summary>
    /// Every persisted Initial Opening line must carry a strictly positive quantity
    /// (PRD §6.6). Zero-quantity lines are not a substitute for explicit zero-stock
    /// initialization (PRD §6.10).
    /// </summary>
    public static Error OpeningQuantityMustBePositive(Guid documentId, Guid lineId, decimal quantity) => Error.Problem(
        "OpeningDocuments.OpeningQuantityMustBePositive",
        "يجب أن يحمل كل بند افتتاحي أولي محفوظ كمية أساسية موجبة تماماً. استخدم التهيئة بالمخزون الصفري للمستودعات الفارغة.",
        new { document_id = documentId, line_id = lineId, quantity });

    /// <summary>
    /// Zero-stock initialization is a separate path from the per-line Initial workflow
    /// (PRD §6.10). A document with zero lines is rejected; an explicit zero-stock
    /// initialization flow must be used.
    /// </summary>
    public static Error UseZeroStockInitialization(Guid warehouseId) => Error.Problem(
        "OpeningDocuments.UseZeroStockInitialization",
        "يجب تهيئة المستودعات الفارغة عبر مسار التهيئة بالمخزون الصفري، وليس عبر مستند افتتاحي فارغ.",
        new { warehouse_id = warehouseId });

    /// <summary>
    /// Reversal of a posted Opening document is refused because downstream operations
    /// (stock movements, asset issues, custody, or referential documents) depend on the
    /// opening state (PRD §6.12).
    /// </summary>
    /// <remarks>
    /// <c>downstream_asset_issue_count</c> counts dependent ROWS, not distinct assets: rows
    /// referencing a source asset through custodies, document-line asset selections, and
    /// inventory-count lines are summed across all three (on top of the downstream asset-issue
    /// history rows), so the count may exceed the number of distinct dependent assets (one
    /// asset referenced by several rows counts once per row). The key name is unchanged.
    /// </remarks>
    public static Error OpeningReversalBlockedByDownstream(
        Guid documentId,
        Guid warehouseId,
        int downstreamMovementCount,
        int downstreamAssetIssueCount) => Error.Conflict(
        "OpeningDocuments.ReversalBlockedByDownstream",
        "لا يمكن عكس مستند الفتح: تعتمد عليه حركات استلام أو صرف أو تحويل أو تسوية لاحقة أو مراجع عهدة لاحقة. أصدر بدلاً منه مستندات تسوية تعويضية.",
        new
        {
            document_id = documentId,
            warehouse_id = warehouseId,
            downstream_movement_count = downstreamMovementCount,
            downstream_asset_issue_count = downstreamAssetIssueCount
        });
}
