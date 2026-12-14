namespace Application.InventoryBalances.Reconciliation;

/// <summary>
/// Classification of one (warehouse, material) key whose cached balance row does not
/// agree with the immutable stock-movement ledger sum. Matched keys and orphan-zero
/// rows are not mismatches and never appear in a result item list.
/// </summary>
public enum InventoryBalanceMismatchKind
{
    /// <summary>A balance row exists but its quantity differs from the ledger sum (ledger sum is not negative).</summary>
    Drifted,

    /// <summary>Ledger movements exist for the key but no balance-cache row exists.</summary>
    MissingCacheRow,

    /// <summary>A balance row exists with a non-zero quantity but the key has no ledger movements at all.</summary>
    OrphanCacheRow,

    /// <summary>The ledger sum itself is negative. Posting guards make this unreachable through the
    /// normal paths, so it signals deeper data corruption; it is reported but never auto-repairable
    /// by design (a later repair step must refuse it).</summary>
    NegativeLedgerSum
}

/// <summary>
/// Maps the closed database-side classification codes produced by the reconciliation
/// SQL to <see cref="InventoryBalanceMismatchKind"/>. The codes are an implementation
/// detail of the single comparison statement, not a wire contract; the mapping is
/// public only so infrastructure implementations of the reconciler can share it.
/// </summary>
public static class InventoryBalanceMismatchKinds
{
    public const string DriftedCode = "Drifted";
    public const string MissingCacheRowCode = "MissingCacheRow";
    public const string OrphanCacheRowCode = "OrphanCacheRow";
    public const string NegativeLedgerSumCode = "NegativeLedgerSum";
    public const string MatchedCode = "Matched";

    public static InventoryBalanceMismatchKind FromDatabaseCode(string code) => code switch
    {
        DriftedCode => InventoryBalanceMismatchKind.Drifted,
        MissingCacheRowCode => InventoryBalanceMismatchKind.MissingCacheRow,
        OrphanCacheRowCode => InventoryBalanceMismatchKind.OrphanCacheRow,
        NegativeLedgerSumCode => InventoryBalanceMismatchKind.NegativeLedgerSum,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Unknown balance-reconciliation classification code.")
    };
}
