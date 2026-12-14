namespace Application.InventoryBalances.Reconciliation;

/// <summary>
/// One mismatching (warehouse, material) key: the cached balance value as stored
/// (null when the cache row is missing) against the ledger-derived quantity.
/// Quantities are exact decimals at the stored precision (18,3); no epsilon is
/// applied anywhere in the comparison.
/// </summary>
/// <param name="WarehouseId">Warehouse of the mismatching key.</param>
/// <param name="MaterialId">Material of the mismatching key.</param>
/// <param name="Kind">How the key disagrees.</param>
/// <param name="BalanceId">Id of the existing balance-cache row, or null when the row is missing.</param>
/// <param name="CachedQuantity">Quantity currently stored in the cache row, or null when missing.</param>
/// <param name="LedgerQuantity">SUM of stock-movement deltas for the key (0 when the key has no movements).</param>
/// <param name="Difference">LedgerQuantity minus (CachedQuantity ?? 0); the signed correction a later manual repair would apply.</param>
/// <param name="MovementCount">Number of ledger movements for the key.</param>
/// <param name="BalanceRowVersion">Concurrency token of the existing cache row, or null when missing. Carried for a later optimistic-concurrency recheck.</param>
/// <param name="LastMovementPostedAtUtc">Latest posted_at_utc among the key's movements, or null when it has none.</param>
public sealed record InventoryBalanceMismatch(
    Guid WarehouseId,
    Guid MaterialId,
    InventoryBalanceMismatchKind Kind,
    Guid? BalanceId,
    decimal? CachedQuantity,
    decimal LedgerQuantity,
    decimal Difference,
    long MovementCount,
    int? BalanceRowVersion,
    DateTime? LastMovementPostedAtUtc);
