using Application.Abstractions.Data;
using Application.InventoryBalances.Reconciliation;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Ledger.Reconciliation;

/// <summary>
/// Database-side implementation of <see cref="IInventoryBalanceReconciler"/>.
/// The whole comparison — balance-key set FULL OUTER JOIN ledger-key set,
/// classification, whole-scope counts, deterministic paging — is ONE SQL
/// statement executed inside a repeatable-read, read-only snapshot
/// (<see cref="IReadOnlySnapshotTransaction"/>), so the page and the summary
/// always describe the same database state and no write can slip through.
/// </summary>
internal sealed class InventoryBalanceReconciler(
    ApplicationDbContext dbContext,
    IReadOnlySnapshotTransaction snapshotTransaction) : IInventoryBalanceReconciler
{
    public async Task<InventoryBalanceReconciliationResult> ReconcileAsync(
        InventoryBalanceReconciliationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<Guid> warehouseIds = request.NormalizeAndValidate();
        int offset = checked((request.Page - 1) * request.PageSize);

        return await snapshotTransaction.ExecuteAsync(async ct =>
        {
            List<ReconciliationRow> rows = await dbContext.Database
                .SqlQueryRaw<ReconciliationRow>(
                    ReconciliationSql,
                    warehouseIds.ToArray(),
                    request.PageSize,
                    offset)
                .ToListAsync(ct);

            InventoryBalanceReconciliationSummary summary = rows.Count > 0
                ? new InventoryBalanceReconciliationSummary(
                    rows[0].TotalKeys,
                    rows[0].MatchedTotal,
                    rows[0].MismatchTotal,
                    rows[0].NegativeTotal,
                    rows[0].OrphanZeroTotal)
                : new InventoryBalanceReconciliationSummary(0, 0, 0, 0, 0);

            var items = rows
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
                .ToList();

            return new InventoryBalanceReconciliationResult(items, summary, request.Page, request.PageSize);
        }, cancellationToken);
    }

    // Single statement, single snapshot: classify every key on either side, carry
    // whole-scope counts as window aggregates on every row, page the mismatches,
    // and append one summary-carrier row (the first classified key) only when the
    // page itself is empty, so correct counts survive empty pages and pages past
    // the end. When the scope has no keys at all there are no rows and the caller
    // defaults the summary to zeros, which is the correct count for an empty set.
    // Parameter {0} is the mandatory warehouse scope, {1} the page size, {2} the offset.
    private const string ReconciliationSql = """
        WITH ledger AS (
            SELECT warehouse_id, material_id,
                   SUM(quantity_delta) AS ledger_quantity,
                   COUNT(*)::bigint AS movement_count,
                   MAX(posted_at_utc) AS last_movement_posted_at_utc
            FROM public.stock_movements
            WHERE warehouse_id = ANY({0})
            GROUP BY warehouse_id, material_id
        ),
        balances AS (
            SELECT id, warehouse_id, material_id, quantity, row_version
            FROM public.inventory_balances
            WHERE warehouse_id = ANY({0})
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
            LIMIT {1} OFFSET {2}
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
