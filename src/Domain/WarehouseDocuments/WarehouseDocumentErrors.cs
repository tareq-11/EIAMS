using Domain.Common;
using SharedKernel;

namespace Domain.WarehouseDocuments;

public static class WarehouseDocumentErrors
{
    public static readonly Error IdempotencyKeyRequired = Error.Problem(
        "WarehouseDocuments.IdempotencyKeyRequired",
        "An Idempotency-Key GUID header is required for this request.");

    public static Error NotFound(Guid documentId) => Error.NotFound(
        "WarehouseDocuments.NotFound",
        $"The warehouse document with the Id = '{documentId}' was not found",
        new { document_id = documentId });

    public static Error InvalidTransition(Guid documentId, DocumentStatus from, DocumentStatus to) => Error.Problem(
        "WarehouseDocuments.InvalidTransition",
        $"Cannot move the document from '{from}' to '{to}'.",
        new { document_id = documentId, from_status = from.ToString(), to_status = to.ToString() });

    public static Error NotEditable(Guid documentId, DocumentStatus currentStatus) => Error.Problem(
        "WarehouseDocuments.NotEditable",
        $"The document with the Id = '{documentId}' is '{currentStatus}' and can only be edited while Draft.",
        new { document_id = documentId, current_status = currentStatus.ToString() });

    public static Error RowVersionMismatch(Guid documentId, int expectedRowVersion, int? currentRowVersion) =>
        Error.Conflict(
            "WarehouseDocuments.RowVersionMismatch",
            "The document was modified by another request; reload and try again.",
            new
            {
                document_id = documentId,
                expected_row_version = expectedRowVersion,
                current_row_version = currentRowVersion
            });

    public static Error LinesRequired(Guid documentId) => Error.Problem(
        "WarehouseDocuments.LinesRequired",
        $"The document with the Id = '{documentId}' must have at least one line before it can be submitted.",
        new { document_id = documentId });

    public static Error CompleteDraftUnsupportedType(DocumentType documentType) => Error.Problem(
        "WarehouseDocuments.CompleteDraftUnsupportedType",
        $"The complete-draft endpoint does not support document type '{documentType}'.",
        new { document_type = documentType.ToString() });

    /// <summary>
    /// The bare create route cannot produce an Opening: an Opening created here carries no
    /// lines, so it could never establish a balance. Every legitimate Opening is created
    /// through the complete-draft endpoint, which requires its opening as-of date, so this
    /// route is refused before the database CHECK constraint can answer a 500.
    /// </summary>
    public static Error BareCreateUnsupportedType(DocumentType documentType) => Error.Problem(
        "WarehouseDocuments.BareCreateUnsupportedType",
        $"The create endpoint does not support document type '{documentType}'.",
        new { document_type = documentType.ToString() });

    public static Error CompleteDraftDetailsMismatch(DocumentType documentType) => Error.Problem(
        "WarehouseDocuments.CompleteDraftDetailsMismatch",
        $"The complete-draft request must include only the type-appropriate details for '{documentType}'.",
        new { document_type = documentType.ToString() });

    public static Error CompleteDraftAssetSelectionCount(Guid lineId) => Error.Problem(
        "WarehouseDocuments.CompleteDraftAssetSelectionCount",
        $"Every serialized asset line must include one asset selection per unit (line '{lineId}').",
        new { line_id = lineId });

    /// <summary>
    /// Receiving and Opening create assets instead of consuming them, so their asset lines carry one
    /// captured identity per unit rather than a selection of assets that already exist.
    /// </summary>
    public static Error CompleteDraftAssetInputCount(Guid lineId, decimal expected, int actual) => Error.Problem(
        "WarehouseDocuments.CompleteDraftAssetInputCount",
        $"An asset line must carry exactly one captured asset identity per unit (line '{lineId}').",
        new { line_id = lineId, expected_units = expected, actual_units = actual });

    public static Error CompleteDraftSerialNumberRequired(Guid lineId, int unitIndex) => Error.Problem(
        "WarehouseDocuments.CompleteDraftSerialNumberRequired",
        $"A serial-tracked material requires a serial number for unit {unitIndex} (line '{lineId}').",
        new { line_id = lineId, unit_index = unitIndex });

    public static Error CompleteDraftSerialNumberNotAllowed(Guid lineId, int unitIndex) => Error.Problem(
        "WarehouseDocuments.CompleteDraftSerialNumberNotAllowed",
        $"A quantity-tracked material does not accept a serial number (unit {unitIndex} of line '{lineId}').",
        new { line_id = lineId, unit_index = unitIndex });

    public static Error CompleteDraftAssetNumberDuplicate(Guid lineId, int unitIndex, string assetNumber) =>
        Error.Problem(
            "WarehouseDocuments.CompleteDraftAssetNumberDuplicate",
            "The same asset number cannot be used twice on one document.",
            new { document_line_id = lineId, unit_index = unitIndex, asset_number = assetNumber });

    public static Error CompleteDraftAssetNumberTaken(Guid lineId, int unitIndex, string assetNumber) =>
        Error.Conflict(
            "WarehouseDocuments.CompleteDraftAssetNumberTaken",
            "An asset with this number already exists; asset numbers must be unique.",
            new { document_line_id = lineId, unit_index = unitIndex, asset_number = assetNumber });

    public static Error PaperReferenceRequired(Guid documentId) => Error.Problem(
        "WarehouseDocuments.PaperReferenceRequired",
        $"The document with the Id = '{documentId}' requires a paper document number and year before it can be submitted.",
        new { document_id = documentId });

    public static Error SignedCopyRequired(Guid documentId) => Error.Problem(
        "WarehouseDocuments.SignedCopyRequired",
        $"The document with the Id = '{documentId}' requires a SignedOriginal attachment before it can be posted.",
        new { document_id = documentId });

    public static Error PostingStrategyNotAvailable(Guid documentId, DocumentType documentType) => Error.Problem(
        "WarehouseDocuments.PostingStrategyNotAvailable",
        $"No posting strategy is registered yet for document type '{documentType}'.",
        new { document_id = documentId, document_type = documentType.ToString() });

    public static Error AlreadyReversed(Guid documentId) => Error.Conflict(
        "WarehouseDocuments.AlreadyReversed",
        $"The document with the Id = '{documentId}' has already been targeted by a reversal.",
        new { document_id = documentId });

    public static Error NotEligibleForReversal(Guid documentId, DocumentStatus currentStatus) => Error.Problem(
        "WarehouseDocuments.NotEligibleForReversal",
        $"The document with the Id = '{documentId}' is '{currentStatus}' and cannot be reversed; only a Posted, non-reversal document can be.",
        new { document_id = documentId, current_status = currentStatus.ToString() });

    public static Error ReversalLineMismatch(Guid documentId) => Error.Problem(
        "WarehouseDocuments.ReversalLineMismatch",
        $"The reversal document with the Id = '{documentId}' does not exactly match its source lines.",
        new { document_id = documentId });

    public static Error ReversalLinesImmutable(Guid documentId) => Error.Problem(
        "WarehouseDocuments.ReversalLinesImmutable",
        $"The copied lines of reversal document '{documentId}' cannot be added, edited, or removed.",
        new { document_id = documentId });

    /// <summary>
    /// Reversal of a posted Receiving document is refused because part of the received goods has
    /// since been issued, transferred out, or adjusted downstream (decision G-1). The counts and
    /// the Arabic remediation text let the UI explain the dependency and direct the user to a
    /// compensating Adjustment document instead of a destructive reversal.
    /// </summary>
    public static Error ReceivingReversalBlockedByDownstream(
        Guid documentId,
        Guid warehouseId,
        int movementCount,
        int assetCount) => Error.Conflict(
        "WarehouseDocuments.ReceivingReversalBlockedByDownstream",
        $"لا يمكن عكس سند الاستلام رقم '{documentId}': توجد كميات صُرفت أو حُوّلت أو عُدّلت لاحقًا وتعتمد على هذا السند في المستودع رقم '{warehouseId}'. عدد الحركات التابعة: {movementCount}، وعدد مراجع الأصول التابعة: {assetCount}. صحّح الفرق عبر سند تسوية.",
        new
        {
            document_id = documentId,
            warehouse_id = warehouseId,
            downstream_movement_count = movementCount,
            downstream_asset_count = assetCount
        });

    public static readonly Error Forbidden = Error.Forbidden(
        "WarehouseDocuments.Forbidden",
        "You are not authorized to manage warehouse documents.");

    /// <summary>
    /// Reversal of a posted Transfer document is refused because an asset the transfer moved is no
    /// longer in the state the transfer left it in: it was issued, transferred on, returned, or
    /// disposed downstream, is under an active custody, or its derived status is Disposed (G-2).
    /// Reversing would relocate it back to the source warehouse while another document owns it, so
    /// the guard fails closed. The Arabic remediation text and the count let the UI direct the user to
    /// a compensating Adjustment document instead.
    /// </summary>
    public static Error TransferReversalBlockedByDownstream(
        Guid documentId,
        Guid warehouseId,
        int downstreamMovementCount,
        int downstreamAssetCount) => Error.Conflict(
        "WarehouseDocuments.TransferReversalBlockedByDownstream",
        $"لا يمكن عكس سند التحويل رقم '{documentId}': الأصول المنقولة لم تعد بحالة صالحة للعكس — صُرفت أو حُوّلت لاحقًا أو لها حيازة سارية في المستودع رقم '{warehouseId}'. عدد الحركات التابعة: {downstreamMovementCount}، وعدد الأصول التابعة: {downstreamAssetCount}. صحّح الفرق عبر سند تسوية.",
        new
        {
            document_id = documentId,
            warehouse_id = warehouseId,
            downstream_movement_count = downstreamMovementCount,
            downstream_asset_count = downstreamAssetCount
        });
}
