using SharedKernel;

namespace Domain.MaterialUnitConversions;

public static class MaterialUnitConversionErrors
{
    public static Error NotFound(Guid conversionId) => Error.NotFound(
        "MaterialUnitConversions.NotFound",
        $"لم يتم العثور على تحويل وحدة المادة بالمعرّف '{conversionId}'");

    public static Error MaterialNotFound(Guid materialId) => Error.NotFound(
        "MaterialUnitConversions.MaterialNotFound",
        $"لم يتم العثور على المادة بالمعرّف '{materialId}'");

    public static Error UnitNotFound(Guid unitId) => Error.NotFound(
        "MaterialUnitConversions.UnitNotFound",
        $"لم يتم العثور على وحدة القياس بالمعرّف '{unitId}'");

    public static Error UnitNotActive(Guid unitId) => Error.Problem(
        "MaterialUnitConversions.UnitNotActive",
        $"وحدة القياس بالمعرّف '{unitId}' غير نشطة.");

    public static readonly Error BaseUnitMismatch = Error.Problem(
        "MaterialUnitConversions.BaseUnitMismatch",
        "يجب أن تكون الوحدة الهدف هي الوحدة الأساسية للمادة");

    public static readonly Error FactorMustBePositive = Error.Problem(
        "MaterialUnitConversions.FactorMustBePositive",
        "يجب أن يكون معامل التحويل أكبر من صفر");

    public static readonly Error SameUnit = Error.Problem(
        "MaterialUnitConversions.SameUnit",
        "يجب أن تختلف وحدة المصدر عن الوحدة الأساسية");

    public static readonly Error UnitTypeMismatch = Error.Problem(
        "MaterialUnitConversions.UnitTypeMismatch",
        "يجب أن يكون لوحدة المصدر والوحدة الأساسية نوع الوحدة نفسه");

    public static readonly Error AlreadyExists = Error.Conflict(
        "MaterialUnitConversions.AlreadyExists",
        "يوجد تحويل من هذه الوحدة لهذه المادة مسبقًا");

    public static Error Archived(Guid conversionId) => Error.Conflict(
        "MaterialUnitConversions.Archived",
        $"تحويل وحدة المادة '{conversionId}' مؤرشف ولا يمكن استخدامه أو تغييره.",
        new { conversion_id = conversionId });

    public static Error RowVersionMismatch(Guid conversionId, int expectedVersion, int? currentVersion) =>
        Error.Conflict(
            "MaterialUnitConversions.RowVersionMismatch",
            "تغيّر تحويل وحدة المادة منذ قراءته. حدّثه وحاول مرة أخرى.",
            new { conversion_id = conversionId, expected_row_version = expectedVersion, current_row_version = currentVersion });

    public static Error ProvenanceInUse(Guid conversionId) => Error.Conflict(
        "MaterialUnitConversions.ProvenanceInUse",
        $"تحويل وحدة المادة بالمعرّف '{conversionId}' جزء بالفعل من مصدر مستند تشغيلي ولا يمكن تغييره أو إزالته بعد الآن",
        new { conversion_id = conversionId });

    public static readonly Error Forbidden = Error.Forbidden(
        "MaterialUnitConversions.Forbidden",
        "لا تملك صلاحية إدارة تحويلات وحدات المواد.");
}
