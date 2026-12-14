namespace Application.InventoryBalances.Reconciliation;

/// <summary>
/// One bounded, warehouse-scoped balance-reconciliation read. Warehouse isolation is
/// explicit and fail-closed: the caller must name at least one warehouse, and the
/// comparison never scans keys outside the named set. Paging is one-based and the
/// page size is capped so a single read stays bounded regardless of ledger size.
/// </summary>
/// <param name="WarehouseIds">The warehouses whose balance keys are compared. Must be non-empty and contain no empty Guid; duplicates are collapsed.</param>
/// <param name="Page">One-based page number.</param>
/// <param name="PageSize">Items per page, between 1 and <see cref="MaxPageSize"/> inclusive.</param>
public sealed record InventoryBalanceReconciliationRequest(
    IReadOnlyCollection<Guid> WarehouseIds,
    int Page = 1,
    int PageSize = 100)
{
    public const int MaxPageSize = 500;

    /// <summary>
    /// Validates the request and returns the distinct warehouse ids in first-seen
    /// order. Throws <see cref="ArgumentException"/>/<see cref="ArgumentOutOfRangeException"/>
    /// on any contract violation instead of silently widening or emptying the scope:
    /// a missing scope is a programming error by the caller, never a full scan.
    /// </summary>
    public IReadOnlyList<Guid> NormalizeAndValidate()
    {
        ArgumentNullException.ThrowIfNull(WarehouseIds);

        if (WarehouseIds.Count == 0)
        {
            throw new ArgumentException(
                "A reconciliation request must name at least one warehouse; an empty scope is refused instead of scanning every warehouse.",
                nameof(WarehouseIds));
        }

        var distinct = new List<Guid>(WarehouseIds.Count);
        var seen = new HashSet<Guid>();
        foreach (Guid warehouseId in WarehouseIds)
        {
            if (warehouseId == Guid.Empty)
            {
                throw new ArgumentException(
                    "Warehouse ids must not contain Guid.Empty.",
                    nameof(WarehouseIds));
            }

            if (seen.Add(warehouseId))
            {
                distinct.Add(warehouseId);
            }
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(Page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(PageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(PageSize, MaxPageSize);

        return distinct;
    }
}
