namespace Application.InventoryBalances.Reconciliation;

/// <summary>
/// Whole-scope counts from the same comparison snapshot as the returned page.
/// Counts cover the requested warehouses only and are correct even when the
/// requested page is empty (no mismatches, or a page past the end).
/// </summary>
/// <param name="TotalKeysCompared">Distinct (warehouse, material) keys seen on either side (balance rows union ledger keys) within the scope.</param>
/// <param name="MatchedCount">Keys whose cached quantity equals the ledger sum, including orphan-zero rows.</param>
/// <param name="MismatchCount">Keys classified as a mismatch (any <see cref="InventoryBalanceMismatchKind"/>).</param>
/// <param name="NegativeLedgerSumCount">Mismatching keys whose ledger sum is negative.</param>
/// <param name="OrphanZeroCount">Matched keys that are balance-only rows with quantity zero and no movements. Informational: not mismatches, never returned as items.</param>
public sealed record InventoryBalanceReconciliationSummary(
    int TotalKeysCompared,
    int MatchedCount,
    int MismatchCount,
    int NegativeLedgerSumCount,
    int OrphanZeroCount);
