using SharedKernel;

namespace Domain.WarehouseDocuments;

public static class WarehouseInitializationStateErrors
{
    public static Error AlreadyReversed(Guid stateId, InitializationStatus status) => Error.Conflict(
        "WarehouseInitialization.AlreadyReversed",
        $"تهيئة المستودع '{stateId}' في الحالة '{status}' ولا يمكن التراجع عنها مجددًا.",
        new { state_id = stateId, status = status.ToString() });
}