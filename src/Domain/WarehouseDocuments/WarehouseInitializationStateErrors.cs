using SharedKernel;

namespace Domain.WarehouseDocuments;

public static class WarehouseInitializationStateErrors
{
    public static Error AlreadyReversed(Guid stateId, InitializationStatus status) => Error.Conflict(
        "WarehouseInitialization.AlreadyReversed",
        $"Warehouse initialization '{stateId}' is in status '{status}' and cannot be reversed again.",
        new { state_id = stateId, status = status.ToString() });
}