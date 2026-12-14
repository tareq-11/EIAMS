using SharedKernel;

namespace Domain.UnitsOfMeasure;

public static class UnitOfMeasureErrors
{
    public static Error NotFound(Guid unitId) => Error.NotFound(
        "UnitsOfMeasure.NotFound",
        $"لم يتم العثور على وحدة القياس بالمعرّف '{unitId}'");

    public static readonly Error Forbidden = Error.Forbidden(
        "UnitsOfMeasure.Forbidden",
        "لا تملك صلاحية إدارة وحدات القياس.");

    public static Error InUse(Guid unitId) => Error.Conflict(
        "UnitsOfMeasure.InUse",
        $"وحدة القياس بالمعرّف '{unitId}' قيد الاستخدام ولا يمكن إلغاء تفعيلها.");
}
