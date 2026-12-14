namespace Application.InventoryBalances.Reconciliation;

/// <summary>
/// One page of mismatches plus the whole-scope summary, both produced by a single
/// database-side comparison statement inside one read-only snapshot. Items are
/// ordered deterministically by (WarehouseId, MaterialId); matched keys never
/// appear in <see cref="Items"/>.
/// </summary>
/// <param name="Items">The requested page of mismatching keys, ordered by warehouse then material.</param>
/// <param name="Summary">Whole-scope counts for the requested warehouse set.</param>
/// <param name="Page">Echoed one-based page number.</param>
/// <param name="PageSize">Echoed page size.</param>
public sealed record InventoryBalanceReconciliationResult(
    IReadOnlyList<InventoryBalanceMismatch> Items,
    InventoryBalanceReconciliationSummary Summary,
    int Page,
    int PageSize);
