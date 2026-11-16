-- QA seed: grant the Opening capability to the QA warehouses.
--
-- WHY: posting an Opening document needs its own capability grant, separate from Receiving
-- (OperationType.Opening, ordinal 6 in src/Domain/Common/OperationType.cs). Without it the API
-- answers 400 OPENING_DOCUMENTS_OPENING_CAPABILITY_NOT_GRANTED. The QA dataset grants
-- Receiving/Issue/Transfer but never Opening, so the first Opening document could only be posted
-- after a manual configuration write.
--
-- WHAT: every warehouse capability that already holds the operational capabilities
-- (Receiving/Issue/Transfer) gets the missing Opening operation.
--
-- SAFETY:
--   * idempotent - a capability that already holds Opening is left untouched, and the unique
--     index on (capability_id, operation_type) turns a concurrent run into a no-op;
--   * never grants Opening to an Initialized warehouse - the first Opening post flips the
--     warehouse to Initialized (warehouse_initialization_states) and it can never be opened
--     again, so a re-run must not hand a second Opening to it;
--   * only Active capabilities are touched - the API refuses a grant on an inactive one.
--
-- RUN: psql -h 127.0.0.1 -U postgres -d eiams -f scripts/qa-seed-warehouse-capabilities.sql

INSERT INTO public.warehouse_capability_operations (id, capability_id, operation_type, created_at_utc)
SELECT gen_random_uuid(), c.id, 'Opening', now()
FROM public.warehouse_capabilities AS c
WHERE c.status = 'Active'
  AND EXISTS (
      SELECT 1
      FROM public.warehouse_capability_operations AS granted
      WHERE granted.capability_id = c.id
        AND granted.operation_type IN ('Receiving', 'Issue', 'Transfer')
  )
  AND NOT EXISTS (
      SELECT 1
      FROM public.warehouse_capability_operations AS granted
      WHERE granted.capability_id = c.id
        AND granted.operation_type = 'Opening'
  )
  AND NOT EXISTS (
      SELECT 1
      FROM public.warehouse_initialization_states AS state
      WHERE state.warehouse_id = c.warehouse_id
        AND state.status = 'Initialized'
  )
ON CONFLICT (capability_id, operation_type) DO NOTHING;

-- Report: the capability matrix of every warehouse, and whether it is already Initialized.
SELECT
    w.name AS warehouse,
    c.id AS capability_id,
    string_agg(o.operation_type, ', ' ORDER BY o.operation_type) AS operations,
    (state.status = 'Initialized') AS initialized
FROM public.warehouse_capabilities AS c
JOIN public.warehouses AS w ON w.id = c.warehouse_id
LEFT JOIN public.warehouse_initialization_states AS state ON state.warehouse_id = w.id
JOIN public.warehouse_capability_operations AS o ON o.capability_id = c.id
GROUP BY w.name, c.id, state.status
ORDER BY w.name;
