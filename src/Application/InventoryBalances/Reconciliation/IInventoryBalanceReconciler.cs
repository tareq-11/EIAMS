namespace Application.InventoryBalances.Reconciliation;

/// <summary>
/// Internal read-only reconciliation core (BAL-03 §5): compares every
/// (warehouse, material) key present on either side — cached balance rows and
/// ledger keys — inside the explicitly requested warehouse scope, and returns
/// only the mismatches, deterministically ordered and bounded to one page.
/// <para>
/// Guarantees: a single consistent database-side comparison (one statement over
/// a read-only snapshot); exact decimal equality; no writes of any kind (the
/// read-only snapshot makes any accidental write fail at the database); the
/// scope is mandatory and fail-closed (see
/// <see cref="InventoryBalanceReconciliationRequest.NormalizeAndValidate"/>).
/// This is an internal capability for later periodic/manual preview use — it is
/// intentionally not a public API operation and performs no repair.
/// </para>
/// </summary>
public interface IInventoryBalanceReconciler
{
    Task<InventoryBalanceReconciliationResult> ReconcileAsync(
        InventoryBalanceReconciliationRequest request,
        CancellationToken cancellationToken = default);
}
