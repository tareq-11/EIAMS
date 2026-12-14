using Domain.Common;
using SharedKernel;

namespace Domain.WarehouseCapabilityOperations;

public static class WarehouseCapabilityOperationErrors
{
    public static Error NotFound(Guid capabilityOperationId) => Error.NotFound(
        "WarehouseCapabilityOperations.NotFound",
        $"لم يتم العثور على عملية قدرة المستودع بالمعرّف '{capabilityOperationId}'",
        new { capability_operation_id = capabilityOperationId });

    public static Error AlreadyGranted(Guid capabilityId, OperationType operationType) => Error.Conflict(
        "WarehouseCapabilityOperations.AlreadyGranted",
        "هذه العملية ممنوحة مسبقًا للقدرة.",
        new { capability_id = capabilityId, operation_type = operationType.ToString() });

    public static Error CapabilityInactive(Guid capabilityId) => Error.Problem(
        "WarehouseCapabilityOperations.CapabilityInactive",
        "يمكن إضافة العمليات إلى القدرة النشطة أو إزالتها منها فقط.",
        new { capability_id = capabilityId });

    public static Error OperationNotGranted(Guid capabilityId, OperationType operationType) => Error.Problem(
        "WarehouseCapabilityOperations.OperationNotGranted",
        $"القدرة بالمعرّف '{capabilityId}' لا تسمح بعملية '{operationType}'.",
        new { capability_id = capabilityId, operation_type = operationType.ToString() });

    public static readonly Error Forbidden = Error.Forbidden(
        "WarehouseCapabilityOperations.Forbidden",
        "لا تملك صلاحية إدارة عمليات قدرة المستودع.");
}
