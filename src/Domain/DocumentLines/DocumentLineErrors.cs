using Domain.Common;
using SharedKernel;

namespace Domain.DocumentLines;

public static class DocumentLineErrors
{
    public static Error NotFound(Guid lineId) => Error.NotFound(
        "DocumentLines.NotFound",
        $"لم يتم العثور على بند المستند بالمعرّف '{lineId}'.",
        new { line_id = lineId });

    public static readonly Error QuantityMustBePositive = Error.Problem(
        "DocumentLines.QuantityMustBePositive",
        "يجب أن تكون الكمية أكبر من صفر.");

    public static readonly Error BaseQuantityMustBePositive = Error.Problem(
        "DocumentLines.BaseQuantityMustBePositive",
        "يجب أن تكون BaseQuantity أكبر من صفر.");

    public static readonly Error UnitPriceMustBeNonNegative = Error.Problem(
        "DocumentLines.UnitPriceMustBeNonNegative",
        "يجب ألا يكون UnitPrice، عند توفيره، سالبًا.");

    public static Error MaterialNotActive(Guid materialId) => Error.Problem(
        "DocumentLines.MaterialNotActive",
        $"يجب أن تكون المادة بالمعرّف '{materialId}' مفعّلة لاستخدامها في بند مستند.",
        new { material_id = materialId });

    public static Error MaterialFamilyNotActive(Guid familyId) => Error.Problem(
        "DocumentLines.MaterialFamilyNotActive",
        $"يجب أن تكون عائلة المادة بالمعرّف '{familyId}' مفعّلة لاستخدامها في بند مستند.",
        new { family_id = familyId });

    public static Error MaterialCategoryNotActive(Guid categoryId) => Error.Problem(
        "DocumentLines.MaterialCategoryNotActive",
        $"يجب أن تكون فئة المادة بالمعرّف '{categoryId}' مفعّلة لاستخدامها في بند مستند.",
        new { category_id = categoryId });

    public static Error MaterialDomainNotActive(Guid materialDomainId) => Error.Problem(
        "DocumentLines.MaterialDomainNotActive",
        $"يجب أن يكون مجال المادة بالمعرّف '{materialDomainId}' مفعّلاً لاستخدامه في بند مستند.",
        new { material_domain_id = materialDomainId });

    public static Error UnitNotFound(Guid unitId) => Error.NotFound(
        "DocumentLines.UnitNotFound",
        $"لم يتم العثور على وحدة القياس بالمعرّف '{unitId}'.",
        new { unit_id = unitId });

    public static Error UnitConversionNotFound(Guid materialId, Guid unitId) => Error.NotFound(
        "DocumentLines.UnitConversionNotFound",
        $"لا يوجد تحويل وحدة نشط من الوحدة '{unitId}' إلى الوحدة الأساسية للمادة للمادة '{materialId}'.",
        new { material_id = materialId, unit_id = unitId });

    public static readonly Error BaseQuantityOverflow = Error.Problem(
        "DocumentLines.BaseQuantityOverflow",
        "الكمية الأساسية المحسوبة لا تتناسب مع decimal(18,3).");

    public static readonly Error QuantityPrecisionInvalid = Error.Problem(
        "DocumentLines.QuantityPrecisionInvalid",
        "يجب أن تتناسب الكمية مع decimal(18,3).");

    public static readonly Error UnitPricePrecisionInvalid = Error.Problem(
        "DocumentLines.UnitPricePrecisionInvalid",
        "يجب أن يكون UnitPrice ضمن decimal(18,2).");

    public static Error OpeningTypeRequired(Guid documentId) => Error.Problem(
        "DocumentLines.OpeningTypeRequired",
        "OpeningType مطلوب لكل بند مستند افتتاحي.",
        new { document_id = documentId });

    public static Error OpeningTypeNotAllowed(Guid documentId) => Error.Problem(
        "DocumentLines.OpeningTypeNotAllowed",
        "يمكن تقديم OpeningType لبند مستند افتتاحي فقط.",
        new { document_id = documentId });

    public static Error OpeningTypeInvalid(Guid documentId, OpeningType openingType) => Error.Problem(
        "DocumentLines.OpeningTypeInvalid",
        "يجب أن تكون قيمة OpeningType قيمة معروفة.",
        new { document_id = documentId, opening_type = (int)openingType });

    public static Error AssetQuantityMustBeWhole(Guid lineId, decimal baseQuantity) => Error.Problem(
        "DocumentLines.AssetQuantityMustBeWhole",
        "يجب أن يحتوي بند الأصل المتتبع على عدد صحيح من الوحدات الأساسية.",
        new { line_id = lineId, base_quantity = baseQuantity });

    public static Error AssetQuantityLimitExceeded(Guid lineId, decimal baseQuantity, int maximum) => Error.Problem(
        "DocumentLines.AssetQuantityLimitExceeded",
        $"لا يمكن لبند الأصل المتتبع أن ينشئ أكثر من {maximum} أصل.",
        new { line_id = lineId, base_quantity = baseQuantity, maximum });

    public static Error AssetDocumentLimitExceeded(Guid documentId, decimal totalAssets, int maximum) => Error.Problem(
        "DocumentLines.AssetDocumentLimitExceeded",
        $"لا يمكن للمستند أن ينشئ أكثر من {maximum} أصل.",
        new { document_id = documentId, total_assets = totalAssets, maximum });

    /// <summary>
    /// Posting found a captured per-unit identity set that no longer describes the line's base
    /// quantity. The line is refused instead of creating a partial set of assets.
    /// </summary>
    public static Error AssetInputCountMismatch(Guid lineId, int expectedUnits, int actualUnits) => Error.Problem(
        "DocumentLines.AssetInputCountMismatch",
        "لم تعد هويات الأصول الملتقطة تطابق عدد وحدات البند.",
        new { line_id = lineId, expected_units = expectedUnits, actual_units = actualUnits });

    /// <summary>The captured identities do not occupy the line's unit slots exactly once each.</summary>
    public static Error AssetInputIndexMismatch(Guid lineId, int unitCount) => Error.Problem(
        "DocumentLines.AssetInputIndexMismatch",
        "يجب أن تغطي هويات الأصول الملتقطة كل خانة وحدة مرة واحدة بالضبط.",
        new { line_id = lineId, unit_count = unitCount });

    public static Error LinesLimitExceeded(Guid documentId, int lineCount, int maximum) => Error.Problem(
        "DocumentLines.LinesLimitExceeded",
        $"لا يمكن أن يحتوي المستند على أكثر من {maximum} بند.",
        new { document_id = documentId, line_count = lineCount, maximum });

    public static Error BaseQuantityMismatch(
        Guid documentId,
        Guid lineId,
        decimal storedBaseQuantity,
        decimal expectedBaseQuantity) => Error.Problem(
            "DocumentLines.BaseQuantityMismatch",
            "الكمية الأساسية المخزنة لم تعد تطابق تحويل الوحدة المفعّل.",
            new
            {
                document_id = documentId,
                line_id = lineId,
                stored_base_quantity = storedBaseQuantity,
                expected_base_quantity = expectedBaseQuantity
            });

    public static Error LineTypeMismatch(
        Guid documentId,
        Guid lineId,
        DocumentLineType currentLineType,
        DocumentLineType expectedLineType) => Error.Problem(
            "DocumentLines.LineTypeMismatch",
            "لم يعد نوع بند المستند يطابق نوع المادة.",
            new
            {
                document_id = documentId,
                line_id = lineId,
                current_line_type = currentLineType.ToString(),
                expected_line_type = expectedLineType.ToString()
            });

    public static Error MaterialProvenanceStale(
        Guid documentId,
        Guid lineId,
        Guid materialId,
        int capturedMaterialVersion,
        int currentMaterialVersion) => Error.Conflict(
            "DocumentLines.MaterialProvenanceStale",
            $"تم التقاط البند مقابل إصدار كتالوج المادة {capturedMaterialVersion}، لكن المادة أصبحت الآن في الإصدار {currentMaterialVersion}. حدّث البند لإعادة التقاط مصدره.",
            new
            {
                document_id = documentId,
                line_id = lineId,
                material_id = materialId,
                captured_material_version = capturedMaterialVersion,
                current_material_version = currentMaterialVersion
            });

    public static Error BaseUnitProvenanceStale(
        Guid documentId,
        Guid lineId,
        Guid materialId,
        Guid capturedBaseUnitId,
        Guid currentBaseUnitId) => Error.Conflict(
            "DocumentLines.BaseUnitProvenanceStale",
            "تم التقاط البند مقابل وحدة أساسية مختلفة للمادة. حدّث البند لإعادة التقاط مصدره.",
            new
            {
                document_id = documentId,
                line_id = lineId,
                material_id = materialId,
                captured_base_unit_id = capturedBaseUnitId,
                current_base_unit_id = currentBaseUnitId
            });

    public static Error ClassificationProvenanceStale(
        Guid documentId,
        Guid lineId,
        Guid materialId,
        string capturedClassification,
        string currentClassification) => Error.Conflict(
            "DocumentLines.ClassificationProvenanceStale",
            "تم التقاط البند مقابل تصنيف مختلف للمادة. حدّث البند لإعادة التقاط مصدره.",
            new
            {
                document_id = documentId,
                line_id = lineId,
                material_id = materialId,
                captured_classification = capturedClassification,
                current_classification = currentClassification
            });

    public static Error ConversionProvenanceStale(
        Guid documentId,
        Guid lineId,
        Guid materialId,
        Guid? capturedConversionId,
        Guid? currentConversionId) => Error.Conflict(
            "DocumentLines.ConversionProvenanceStale",
            "تحويل الوحدة الملتقط مع البند لم يعد هو التحويل المفعّل لوحدته. حدّث البند لإعادة التقاط مصدره.",
            new
            {
                document_id = documentId,
                line_id = lineId,
                material_id = materialId,
                captured_conversion_id = capturedConversionId,
                current_conversion_id = currentConversionId
            });

    public static Error ConversionProvenanceChanged(
        Guid documentId,
        Guid lineId,
        Guid conversionId,
        decimal capturedFactor,
        decimal currentFactor) => Error.Conflict(
            "DocumentLines.ConversionProvenanceChanged",
            "تغيّر عامل تحويل الوحدة الذي يستخدمه البند منذ التقاط البند. حدّث البند لإعادة التقاط مصدره.",
            new
            {
                document_id = documentId,
                line_id = lineId,
                conversion_id = conversionId,
                captured_factor = capturedFactor,
                current_factor = currentFactor
            });

    /// <summary>
    /// The line carries no catalog snapshot, so its material classification revision, base unit and
    /// conversion factor were never recorded and cannot be proven at submit or post. It is refused
    /// instead of being re-interpreted against the live catalog; re-capturing the line (updating it
    /// while its document is still a draft) is the only way forward, which re-reads the live catalog
    /// deliberately instead of guessing what the line used to mean.
    /// </summary>
    public static Error ProvenanceNotCaptured(Guid documentId, Guid lineId) => Error.Conflict(
        "DocumentLines.ProvenanceNotCaptured",
        "أُنشئ بند المستند قبل التقاط مصدر المادة، لذلك مراجعة الكتالوج التي كُتب مقابلها غير معروفة ولا يمكن تقديمه أو ترحيله. حدّث البند لإعادة التقاط مصدره مقابل الكتالوج الحالي، أو ألغِ المستند.",
        new { document_id = documentId, line_id = lineId });

    /// <summary>
    /// The stored snapshot is incomplete: a catalog revision was recorded but part of the snapshot is
    /// missing. This is a corrupt row rather than a legacy fact, so it is reported distinctly instead
    /// of being treated as "لم يتم الالتقاط مطلقًا".
    /// </summary>
    public static Error ProvenanceIncomplete(Guid documentId, Guid lineId, int? storedMaterialVersion) =>
        Error.Conflict(
            "DocumentLines.ProvenanceIncomplete",
            "يخزّن بند المستند لقطة جزئية لمصدر المادة، ولا يمكن تفسيرها. حدّث البند لإعادة التقاط مصدره مقابل الكتالوج الحالي.",
            new
            {
                document_id = documentId,
                line_id = lineId,
                stored_material_version = storedMaterialVersion
            });

    /// <summary>An incomplete provenance capture was rejected before it could be stored.</summary>
    public static Error ProvenanceCaptureInvalid(string field, string reason) => Error.Problem(
        "DocumentLines.ProvenanceCaptureInvalid",
        $"مصدر المادة الملتقط غير كامل: {field} {reason}.",
        new { field });
}
