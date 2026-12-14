using Domain.Common;
using SharedKernel;

namespace Domain.WarehouseDocuments;

public static class WarehouseDocumentErrors
{
    public static readonly Error IdempotencyKeyRequired = Error.Problem(
        "WarehouseDocuments.IdempotencyKeyRequired",
        "مطلوب ترويسة Idempotency-Key من نوع GUID لهذا الطلب.");

    public static Error NotFound(Guid documentId) => Error.NotFound(
        "WarehouseDocuments.NotFound",
        $"لم يتم العثور على مستند المستودع بالمعرّف '{documentId}'",
        new { document_id = documentId });

    public static Error InvalidTransition(Guid documentId, DocumentStatus from, DocumentStatus to) => Error.Problem(
        "WarehouseDocuments.InvalidTransition",
        $"لا يمكن نقل المستند من '{from}' إلى '{to}'.",
        new { document_id = documentId, from_status = from.ToString(), to_status = to.ToString() });

    public static Error NotEditable(Guid documentId, DocumentStatus currentStatus) => Error.Problem(
        "WarehouseDocuments.NotEditable",
        $"المستند بالمعرّف '{documentId}' في الحالة '{currentStatus}' ولا يمكن تعديله إلا في حالة المسودة.",
        new { document_id = documentId, current_status = currentStatus.ToString() });

    public static Error RowVersionMismatch(Guid documentId, int expectedRowVersion, int? currentRowVersion) =>
        Error.Conflict(
            "WarehouseDocuments.RowVersionMismatch",
            "تم تعديل المستند بطلب آخر؛ أعد التحميل ثم حاول مجدداً.",
            new
            {
                document_id = documentId,
                expected_row_version = expectedRowVersion,
                current_row_version = currentRowVersion
            });

    public static Error LinesRequired(Guid documentId) => Error.Problem(
        "WarehouseDocuments.LinesRequired",
        $"يجب أن يحتوي المستند بالمعرّف '{documentId}' على بند واحد على الأقل قبل تقديمه.",
        new { document_id = documentId });

    public static Error CompleteDraftUnsupportedType(DocumentType documentType) => Error.Problem(
        "WarehouseDocuments.CompleteDraftUnsupportedType",
        $"نقطة نهاية إكمال المسودة لا تدعم نوع المستند '{documentType}'.",
        new { document_type = documentType.ToString() });

    /// <summary>
    /// The bare create route cannot produce an Opening: an Opening created here carries no
    /// lines, so it could never establish a balance. Every legitimate Opening is created
    /// through the complete-draft endpoint, which requires its opening as-of date, so this
    /// route is refused before the database CHECK constraint can answer a 500.
    /// </summary>
    public static Error BareCreateUnsupportedType(DocumentType documentType) => Error.Problem(
        "WarehouseDocuments.BareCreateUnsupportedType",
        $"نقطة نهاية الإنشاء لا تدعم نوع المستند '{documentType}'.",
        new { document_type = documentType.ToString() });

    public static Error CompleteDraftDetailsMismatch(DocumentType documentType) => Error.Problem(
        "WarehouseDocuments.CompleteDraftDetailsMismatch",
        $"يجب أن يتضمن طلب إكمال المسودة التفاصيل المناسبة للنوع فقط لمستند '{documentType}'.",
        new { document_type = documentType.ToString() });

    public static Error CompleteDraftAssetSelectionCount(Guid lineId) => Error.Problem(
        "WarehouseDocuments.CompleteDraftAssetSelectionCount",
        $"يجب أن يتضمن كل بند أصل مُسلسل اختيار أصل واحد لكل وحدة (بند '{lineId}').",
        new { line_id = lineId });

    /// <summary>
    /// Receiving and Opening create assets instead of consuming them, so their asset lines carry one
    /// captured identity per unit rather than a selection of assets that already exist.
    /// </summary>
    public static Error CompleteDraftAssetInputCount(Guid lineId, decimal expected, int actual) => Error.Problem(
        "WarehouseDocuments.CompleteDraftAssetInputCount",
        $"يجب أن يتضمن بند الأصل معرّف أصل ملتقطًا واحدًا بالضبط لكل وحدة (البند '{lineId}').",
        new { line_id = lineId, expected_units = expected, actual_units = actual });

    public static Error CompleteDraftSerialNumberRequired(Guid lineId, int unitIndex) => Error.Problem(
        "WarehouseDocuments.CompleteDraftSerialNumberRequired",
        $"تتطلب المادة المتتبعة بالرقم التسلسلي رقمًا تسلسليًا للوحدة {unitIndex} (البند '{lineId}').",
        new { line_id = lineId, unit_index = unitIndex });

    public static Error CompleteDraftSerialNumberNotAllowed(Guid lineId, int unitIndex) => Error.Problem(
        "WarehouseDocuments.CompleteDraftSerialNumberNotAllowed",
        $"لا تقبل المادة المتتبعة بالكمية رقمًا تسلسليًا (الوحدة {unitIndex} من البند '{lineId}').",
        new { line_id = lineId, unit_index = unitIndex });

    public static Error CompleteDraftAssetNumberDuplicate(Guid lineId, int unitIndex, string assetNumber) =>
        Error.Problem(
            "WarehouseDocuments.CompleteDraftAssetNumberDuplicate",
            "لا يمكن استخدام رقم الأصل نفسه مرتين في مستند واحد.",
            new { document_line_id = lineId, unit_index = unitIndex, asset_number = assetNumber });

    public static Error CompleteDraftAssetNumberTaken(Guid lineId, int unitIndex, string assetNumber) =>
        Error.Conflict(
            "WarehouseDocuments.CompleteDraftAssetNumberTaken",
            "يوجد أصل بهذا الرقم مسبقًا؛ يجب أن تكون أرقام الأصول فريدة.",
            new { document_line_id = lineId, unit_index = unitIndex, asset_number = assetNumber });

    public static Error PaperReferenceRequired(Guid documentId) => Error.Problem(
        "WarehouseDocuments.PaperReferenceRequired",
        $"يتطلب المستند بالمعرّف '{documentId}' رقم مستند ورقي وسنة قبل تقديمه.",
        new { document_id = documentId });

    public static Error SignedCopyRequired(Guid documentId) => Error.Problem(
        "WarehouseDocuments.SignedCopyRequired",
        $"يتطلب المستند بالمعرّف '{documentId}' مرفق نسخة موقعة أصلية قبل ترحيله.",
        new { document_id = documentId });

    public static Error PostingStrategyNotAvailable(Guid documentId, DocumentType documentType) => Error.Problem(
        "WarehouseDocuments.PostingStrategyNotAvailable",
        $"لا توجد استراتيجية ترحيل مسجلة بعد لنوع المستند '{documentType}'.",
        new { document_id = documentId, document_type = documentType.ToString() });

    public static Error AlreadyReversed(Guid documentId) => Error.Conflict(
        "WarehouseDocuments.AlreadyReversed",
        $"المستند بالمعرّف '{documentId}' استُهدف مسبقاً بعكس.",
        new { document_id = documentId });

    public static Error NotEligibleForReversal(Guid documentId, DocumentStatus currentStatus) => Error.Problem(
        "WarehouseDocuments.NotEligibleForReversal",
        $"المستند بالمعرّف '{documentId}' في الحالة '{currentStatus}' ولا يمكن عكسه؛ لا يجوز عكس إلا المستند المُرحَّل وغير العكسي.",
        new { document_id = documentId, current_status = currentStatus.ToString() });

    public static Error ReversalLineMismatch(Guid documentId) => Error.Problem(
        "WarehouseDocuments.ReversalLineMismatch",
        $"مستند التراجع بالمعرّف '{documentId}' لا يطابق بنوده المصدرية مطابقة تامة.",
        new { document_id = documentId });

    public static Error ReversalLinesImmutable(Guid documentId) => Error.Problem(
        "WarehouseDocuments.ReversalLinesImmutable",
        $"لا يمكن إضافة بنود مستند العكس المنسوخة '{documentId}' أو تعديلها أو إزالتها.",
        new { document_id = documentId });

    /// <summary>
    /// Reversal of a posted Receiving document is refused because part of the received goods has
    /// since been issued, transferred out, or adjusted downstream (decision G-1). The counts and
    /// the Arabic remediation text let the UI explain the dependency and direct the user to a
    /// compensating Adjustment document instead of a destructive reversal.
    /// </summary>
    /// <remarks>
    /// <c>downstream_asset_count</c> = (when downstream usage exists) the distinct source-asset
    /// count + a dependent-reference component. Only that component counts dependent ROWS, not
    /// distinct assets: rows referencing a source asset through custodies, document-line asset
    /// selections, and inventory-count lines are summed across all three, so that component may
    /// exceed the number of distinct dependent assets (one asset referenced by several rows counts
    /// once per row). The key name is unchanged.
    /// </remarks>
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
        "لا تملك صلاحية إدارة مستندات المستودع.");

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
