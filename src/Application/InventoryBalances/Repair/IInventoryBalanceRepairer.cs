using SharedKernel;

namespace Application.InventoryBalances.Repair;

/// <summary>
/// Applies only explicitly selected preview mismatches. Implementations must enforce
/// the repair permission and warehouse scope for ActorId, re-read under the shared
/// inventory-key locks, and persist the audit atomically with balance changes.
/// </summary>
public interface IInventoryBalanceRepairer
{
    Task<Result<InventoryBalanceRepairResult>> RepairAsync(
        InventoryBalanceRepairRequest request,
        CancellationToken cancellationToken = default);
}
