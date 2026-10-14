using SharedKernel;

namespace Domain.WarehouseDocuments;

public static class OpeningDocumentErrors
{
    public static Error CorrectionRequiresAdjustment(Guid documentId, Guid lineId) => Error.Problem(
        "OpeningDocuments.CorrectionRequiresAdjustment",
        "Opening corrections must be recorded through an Adjustment document.",
        new { document_id = documentId, line_id = lineId });

    public static Error DuplicateMaterial(Guid documentId, Guid materialId) => Error.Problem(
        "OpeningDocuments.DuplicateMaterial",
        "An Opening document can contain a material only once.",
        new { document_id = documentId, material_id = materialId });

    public static Error AlreadyInitialized(Guid warehouseId, Guid materialId) => Error.Conflict(
        "OpeningDocuments.AlreadyInitialized",
        "This warehouse and material already have stock history and cannot receive an Initial Opening balance.",
        new { warehouse_id = warehouseId, material_id = materialId });

    /// <summary>
    /// The warehouse has already been initialized (with positive or zero stock) and cannot
    /// receive a new Initial Opening document. This is the warehouse-level gate that
    /// complements <see cref="AlreadyInitialized"/> at the (warehouse, material) level.
    /// </summary>
    public static Error WarehouseAlreadyInitialized(Guid warehouseId, DateOnly? asOfDate, bool? zeroStock) => Error.Conflict(
        "OpeningDocuments.WarehouseAlreadyInitialized",
        "This warehouse has already completed initialization. Post-posting corrections must use the Adjustment workflow.",
        new { warehouse_id = warehouseId, as_of_date = asOfDate, zero_stock = zeroStock });

    /// <summary>
    /// The opening document is missing the <c>opening_as_of_date</c> field required to record
    /// the cut-off date the inventory represents (PRD §6.4).
    /// </summary>
    public static Error OpeningAsOfDateRequired(Guid documentId) => Error.Problem(
        "OpeningDocuments.OpeningAsOfDateRequired",
        "Opening documents must declare the cut-off date the stock physically represents.",
        new { document_id = documentId });

    /// <summary>
    /// The warehouse has not been granted the Opening capability for the material's domain
    /// (PRD §6.7, D-OPEN-02). The capability must be added before an Opening document can
    /// be posted.
    /// </summary>
    public static Error OpeningCapabilityNotGranted(Guid warehouseId, Guid materialId) => Error.Problem(
        "OpeningDocuments.OpeningCapabilityNotGranted",
        "The warehouse is not granted the Opening operation for this material's domain. Grant the Opening capability before posting.",
        new { warehouse_id = warehouseId, material_id = materialId });

    /// <summary>
    /// Every persisted Initial Opening line must carry a strictly positive quantity
    /// (PRD §6.6). Zero-quantity lines are not a substitute for explicit zero-stock
    /// initialization (PRD §6.10).
    /// </summary>
    public static Error OpeningQuantityMustBePositive(Guid documentId, Guid lineId, decimal quantity) => Error.Problem(
        "OpeningDocuments.OpeningQuantityMustBePositive",
        "Each persisted Initial Opening line must carry a strictly positive base quantity. Use zero-stock initialization for empty warehouses.",
        new { document_id = documentId, line_id = lineId, quantity });

    /// <summary>
    /// Zero-stock initialization is a separate path from the per-line Initial workflow
    /// (PRD §6.10). A document with zero lines is rejected; an explicit zero-stock
    /// initialization flow must be used.
    /// </summary>
    public static Error UseZeroStockInitialization(Guid warehouseId) => Error.Problem(
        "OpeningDocuments.UseZeroStockInitialization",
        "Empty warehouses must be initialized through the zero-stock initialization path, not an empty Opening document.",
        new { warehouse_id = warehouseId });

    /// <summary>
    /// Reversal of a posted Opening document is refused because downstream operations
    /// (stock movements, asset issues, custody, or referential documents) depend on the
    /// opening state (PRD §6.12).
    /// </summary>
    public static Error OpeningReversalBlockedByDownstream(
        Guid documentId,
        Guid warehouseId,
        int downstreamMovementCount,
        int downstreamAssetIssueCount) => Error.Conflict(
        "OpeningDocuments.ReversalBlockedByDownstream",
        "The Opening document cannot be reversed: subsequent receiving/issue/transfer/adjustment movements or custody references depend on it. Issue compensating Adjustment documents instead.",
        new
        {
            document_id = documentId,
            warehouse_id = warehouseId,
            downstream_movement_count = downstreamMovementCount,
            downstream_asset_issue_count = downstreamAssetIssueCount
        });
}
