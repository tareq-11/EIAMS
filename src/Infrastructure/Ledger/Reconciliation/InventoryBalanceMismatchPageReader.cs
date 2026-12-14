using Application.Abstractions.Data;
using Application.InventoryBalances.Reconciliation;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Ledger.Reconciliation;

/// <summary>
/// Filter-aware mismatch read for the public preview/export contracts. The optional
/// material filter is applied before aggregation, summary counts, and pagination.
/// A single SQL statement per read keeps each response internally snapshot-consistent.
/// </summary>
internal sealed class InventoryBalanceMismatchPageReader(
    ApplicationDbContext dbContext,
    IReadOnlySnapshotTransaction snapshotTransaction) : IInventoryBalanceMismatchPageReader
{
    public async Task<InventoryBalanceReconciliationResult> ReadAsync(
        IReadOnlyCollection<Guid> warehouseIds,
        Guid? materialId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(warehouseIds);
        if (warehouseIds.Count == 0 || warehouseIds.Any(id => id == Guid.Empty))
        {
            throw new ArgumentException("A mismatch read requires a non-empty valid warehouse scope.", nameof(warehouseIds));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, 10_001);

        Guid[] scopedWarehouseIds = warehouseIds.Distinct().Order().ToArray();
        int offset = checked((page - 1) * pageSize);
        object materialFilter = materialId.HasValue ? materialId.Value : DBNull.Value;
        return await snapshotTransaction.ExecuteAsync(async ct =>
        {
            List<ReconciliationRow> rows = await dbContext.Database
                .SqlQueryRaw<ReconciliationRow>(MismatchSql, scopedWarehouseIds, materialFilter, pageSize, offset)
                .ToListAsync(ct);

            InventoryBalanceReconciliationSummary summary = rows.Count > 0
                ? new InventoryBalanceReconciliationSummary(
                    rows[0].TotalKeys,
                    rows[0].MatchedTotal,
                    rows[0].MismatchTotal,
                    rows[0].NegativeTotal,
                    rows[0].OrphanZeroTotal)
                : new InventoryBalanceReconciliationSummary(0, 0, 0, 0, 0);

            IReadOnlyList<InventoryBalanceMismatch> items = rows
                .Where(row => !row.IsSummaryCarrier)
                .Select(row => new InventoryBalanceMismatch(
                    row.WarehouseId,
                    row.MaterialId,
                    InventoryBalanceMismatchKinds.FromDatabaseCode(row.Kind),
                    row.BalanceId,
                    row.CachedQuantity,
                    row.LedgerQuantity,
                    row.LedgerQuantity - (row.CachedQuantity ?? 0m),
                    row.MovementCount,
                    row.BalanceRowVersion,
                    row.LastMovementPostedAtUtc))
                .ToArray();

            return new InventoryBalanceReconciliationResult(items, summary, page, pageSize);
        }, cancellationToken);
    }

    private const string MismatchSql = """
        WITH ledger AS (
            SELECT warehouse_id, material_id,
                   SUM(quantity_delta) AS ledger_quantity,
                   COUNT(*)::bigint AS movement_count,
                   MAX(posted_at_utc) AS last_movement_posted_at_utc
            FROM public.stock_movements
            WHERE warehouse_id = ANY({0})
              AND (CAST({1} AS uuid) IS NULL OR material_id = CAST({1} AS uuid))
            GROUP BY warehouse_id, material_id
        ),
        balances AS (
            SELECT id, warehouse_id, material_id, quantity, row_version
            FROM public.inventory_balances
            WHERE warehouse_id = ANY({0})
              AND (CAST({1} AS uuid) IS NULL OR material_id = CAST({1} AS uuid))
        ),
        classified AS (
            SELECT
                COALESCE(b.warehouse_id, l.warehouse_id) AS warehouse_id,
                COALESCE(b.material_id, l.material_id) AS material_id,
                b.id AS balance_id,
                b.quantity AS cached_quantity,
                b.row_version AS balance_row_version,
                COALESCE(l.ledger_quantity, 0) AS ledger_quantity,
                COALESCE(l.movement_count, 0) AS movement_count,
                l.last_movement_posted_at_utc AS last_movement_posted_at_utc,
                CASE
                    WHEN COALESCE(l.ledger_quantity, 0) < 0 THEN 'NegativeLedgerSum'
                    WHEN b.id IS NULL THEN 'MissingCacheRow'
                    WHEN l.warehouse_id IS NULL AND b.quantity <> 0 THEN 'OrphanCacheRow'
                    WHEN b.quantity <> COALESCE(l.ledger_quantity, 0) THEN 'Drifted'
                    ELSE 'Matched'
                END AS kind
            FROM balances b
            FULL OUTER JOIN ledger l
                ON l.warehouse_id = b.warehouse_id
                AND l.material_id = b.material_id
        ),
        counted AS (
            SELECT classified.*,
                   CAST(COUNT(*) OVER () AS integer) AS total_keys,
                   CAST(COUNT(*) FILTER (WHERE kind <> 'Matched') OVER () AS integer) AS mismatch_total,
                   CAST(COUNT(*) FILTER (WHERE kind = 'Matched') OVER () AS integer) AS matched_total,
                   CAST(COUNT(*) FILTER (WHERE kind = 'NegativeLedgerSum') OVER () AS integer) AS negative_total,
                   CAST(COUNT(*) FILTER (WHERE kind = 'Matched' AND balance_id IS NOT NULL AND movement_count = 0) OVER () AS integer) AS orphan_zero_total
            FROM classified
        ),
        paged AS (
            SELECT * FROM counted
            WHERE kind <> 'Matched'
            ORDER BY warehouse_id, material_id
            LIMIT {2} OFFSET {3}
        )
        SELECT warehouse_id,
               material_id,
               balance_id,
               cached_quantity,
               ledger_quantity,
               movement_count,
               balance_row_version,
               last_movement_posted_at_utc,
               kind,
               total_keys,
               mismatch_total,
               matched_total,
               negative_total,
               orphan_zero_total,
               false AS is_summary_carrier
        FROM paged
        UNION ALL
        SELECT warehouse_id,
               material_id,
               balance_id,
               cached_quantity,
               ledger_quantity,
               movement_count,
               balance_row_version,
               last_movement_posted_at_utc,
               kind,
               total_keys,
               mismatch_total,
               matched_total,
               negative_total,
               orphan_zero_total,
               true AS is_summary_carrier
        FROM (SELECT * FROM counted ORDER BY warehouse_id, material_id LIMIT 1) AS first_key
        WHERE NOT EXISTS (SELECT 1 FROM paged)
        ORDER BY warehouse_id, material_id
        """;

    private sealed class ReconciliationRow
    {
#pragma warning disable S3459, S1144 // EF materializes these members from raw SQL.
        public Guid WarehouseId { get; set; }
        public Guid MaterialId { get; set; }
        public Guid? BalanceId { get; set; }
        public decimal? CachedQuantity { get; set; }
        public decimal LedgerQuantity { get; set; }
        public long MovementCount { get; set; }
        public int? BalanceRowVersion { get; set; }
        public DateTime? LastMovementPostedAtUtc { get; set; }
        public string Kind { get; set; } = string.Empty;
        public int TotalKeys { get; set; }
        public int MismatchTotal { get; set; }
        public int MatchedTotal { get; set; }
        public int NegativeTotal { get; set; }
        public int OrphanZeroTotal { get; set; }
        public bool IsSummaryCarrier { get; set; }
#pragma warning restore S3459, S1144
    }
}
