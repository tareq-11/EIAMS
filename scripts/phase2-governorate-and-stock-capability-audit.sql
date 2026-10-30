\set ON_ERROR_STOP on

-- Phase 2 preparation audit for decisions 072 and 066A/066B.
-- READ ONLY: this script inventories every site, count reason, warehouse and
-- warehouse/domain/operation tuple in the selected database. It does not guess
-- approved governorate values or change any row.
-- Review query output under the target's data-access policy; count reasons may
-- contain operational or personal information and must not be copied into source control.
-- Before enabling WarehouseCapabilityMigration:UseOperationCapabilities, review
-- query 3a. Returned active CanHoldStock=false warehouses with active grants
-- are latent-capability risks. This script never removes grants.

BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '30000ms';
SET LOCAL lock_timeout = '2000ms';

-- 1. Full missing-governorate inventory (all affected SiteIds, not sample IDs).
SELECT
    s.id AS site_id,
    s.code AS site_code,
    s.name AS site_name,
    s.organization_id,
    s.status,
    s.governorate_code
FROM public.sites AS s
WHERE s.governorate_code IS NULL OR btrim(s.governorate_code) = ''
ORDER BY s.code, s.id;

-- 1a. Coverage summary. This deliberately reports the entire site population,
-- so the null numerator can be reconciled with query 1.
SELECT
    count(*) AS site_count,
    count(*) FILTER (WHERE s.governorate_code IS NULL OR btrim(s.governorate_code) = '')
        AS missing_or_blank_governorate_code_count,
    count(*) FILTER (WHERE s.governorate_code IS NOT NULL AND btrim(s.governorate_code) <> '')
        AS populated_governorate_code_count
FROM public.sites AS s;

-- 2. Existing count reasons, row by row. Keep this output in the approved
-- operational review channel; do not paste literal reason text into a repo artifact.
SELECT
    c.id AS count_id,
    c.warehouse_id,
    w.code AS warehouse_code,
    c.status,
    c.count_type,
    c.freeze_policy,
    c.freeze_policy_reason,
    c.abort_reason,
    c.planned_at_utc,
    c.started_at_utc,
    c.completed_at_utc,
    c.closed_at_utc,
    c.aborted_at_utc
FROM public.inventory_counts AS c
JOIN public.warehouses AS w ON w.id = c.warehouse_id
WHERE NULLIF(btrim(c.freeze_policy_reason), '') IS NOT NULL
   OR NULLIF(btrim(c.abort_reason), '') IS NOT NULL
ORDER BY c.warehouse_id, c.planned_at_utc, c.id;

-- 2a. Counts by status/policy and reason presence, including rows with no text.
-- This permits completeness checks without relying only on the detail result above.
SELECT
    c.status,
    c.freeze_policy,
    count(*) AS count_total,
    count(*) FILTER (WHERE NULLIF(btrim(c.freeze_policy_reason), '') IS NOT NULL)
        AS populated_freeze_reason_count,
    count(*) FILTER (WHERE NULLIF(btrim(c.abort_reason), '') IS NOT NULL)
        AS populated_abort_reason_count
FROM public.inventory_counts AS c
GROUP BY c.status, c.freeze_policy
ORDER BY c.status, c.freeze_policy;

-- 3. Warehouse-level baseline. This includes warehouses with no material-domain
-- capability row, and sites' current governorate value for transfer-policy review.
SELECT
    w.id AS warehouse_id,
    w.code AS warehouse_code,
    w.name AS warehouse_name,
    w.site_id,
    s.code AS site_code,
    s.governorate_code,
    w.status AS warehouse_status,
    w.can_hold_stock,
    w.organizational_unit_id
FROM public.warehouses AS w
LEFT JOIN public.sites AS s ON s.id = w.site_id
ORDER BY w.code, w.id;

-- 4. Complete warehouse x material-domain x OperationType matrix. OperationType
-- values are copied from Domain.Common.OperationType in this branch:
-- Receiving, Issue, Transfer, Count, Return, Adjustment, Opening.
-- `has_operation_row` is the persisted grant; `effective_capability_check_pass`
-- models CapabilityCheckService's active warehouse/domain/capability plus
-- CanHoldStock and operation-row requirements. It is not a prediction for every
-- endpoint, because some paths check CanHoldStock without consulting a domain.
WITH operation_types(operation_type) AS (
    VALUES
        ('Receiving'::text),
        ('Issue'::text),
        ('Transfer'::text),
        ('Count'::text),
        ('Return'::text),
        ('Adjustment'::text),
        ('Opening'::text)
)
SELECT
    w.id AS warehouse_id,
    w.code AS warehouse_code,
    w.site_id,
    s.governorate_code,
    w.status AS warehouse_status,
    w.can_hold_stock,
    d.id AS material_domain_id,
    d.code AS material_domain_code,
    d.name AS material_domain_name,
    d.status AS material_domain_status,
    c.id AS capability_id,
    c.status AS capability_status,
    operation_types.operation_type,
    (co.id IS NOT NULL) AS has_operation_row,
    (
        w.status = 'Active'
        AND w.can_hold_stock
        AND d.status = 'Active'
        AND c.status = 'Active'
        AND co.id IS NOT NULL
    ) AS effective_capability_check_pass
FROM public.warehouses AS w
CROSS JOIN public.material_domains AS d
CROSS JOIN operation_types
LEFT JOIN public.sites AS s ON s.id = w.site_id
LEFT JOIN public.warehouse_capabilities AS c
    ON c.warehouse_id = w.id AND c.material_domain_id = d.id
LEFT JOIN public.warehouse_capability_operations AS co
    ON co.capability_id = c.id AND co.operation_type = operation_types.operation_type
ORDER BY w.code, w.id, d.code, d.id, operation_types.operation_type;

-- 3a. Rollout gate: active warehouses currently blocked by CanHoldStock=false
-- but carrying active operation grants. Every returned row requires an explicit
-- owner decision before capability mode is enabled; this query is read-only.
SELECT
    w.id AS warehouse_id,
    w.code AS warehouse_code,
    w.status AS warehouse_status,
    count(DISTINCT (c.id, co.operation_type)) AS active_grant_count,
    array_agg(DISTINCT d.code ORDER BY d.code) AS domains_with_active_grants,
    array_agg(DISTINCT co.operation_type ORDER BY co.operation_type) AS active_operations
FROM public.warehouses AS w
JOIN public.warehouse_capabilities AS c
    ON c.warehouse_id = w.id AND c.status = 'Active'
JOIN public.material_domains AS d
    ON d.id = c.material_domain_id AND d.status = 'Active'
JOIN public.warehouse_capability_operations AS co
    ON co.capability_id = c.id
WHERE w.status = 'Active'
  AND NOT w.can_hold_stock
GROUP BY w.id, w.code, w.status
ORDER BY w.code, w.id;

COMMIT;
