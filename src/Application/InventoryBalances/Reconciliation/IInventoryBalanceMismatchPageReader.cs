namespace Application.InventoryBalances.Reconciliation;

/// <summary>
/// Reads one bounded, filter-aware mismatch page. Warehouse ids must already be
/// restricted by the authenticated caller's permission scope; the implementation
/// applies that scope and the optional material filter in SQL before counting and
/// paging, in one read-only snapshot.
/// </summary>
public interface IInventoryBalanceMismatchPageReader
{
    Task<InventoryBalanceReconciliationResult> ReadAsync(
        IReadOnlyCollection<Guid> warehouseIds,
        Guid? materialId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);
}
