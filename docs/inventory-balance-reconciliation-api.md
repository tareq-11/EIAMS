# Inventory balance reconciliation API (BAL-03C2)

This is the frontend wire contract for the backend reconciliation API. Routes
are under `/api/v1`; all JSON responses use the standard `{ success, data,
pagination, meta }` envelope except CSV downloads.

## Permission and scope

- `inventory.balance.verify`: explicitly assignable; required for preview and
  CSV export. Assignments can be enterprise, site, or warehouse scoped.
- `inventory.balance.repair`: explicitly assignable; required in addition to
  `inventory.balance.verify` for repairs, and only warehouse scope is allowed.
- Neither permission is granted to seeded roles or the administrator seed.
  Assign them deliberately through role-permission administration.
- Out-of-scope warehouse IDs are concealed as `404`.

## Preview

`GET /api/v1/inventory/balances/mismatches?warehouseId={guid}&materialId={guid}&page=1&pageSize=25`

`warehouseId` and `materialId` are optional filters. Page size is 1-100.
Without an explicit warehouse, the user's full assigned verification scope is
used; an empty scope returns an empty page. The response's `data` contains:

```json
{
  "items": [{
    "warehouseId": "guid",
    "warehouseCode": "WH-01",
    "warehouseName": "المستودع",
    "materialId": "guid",
    "materialCode": "MAT-01",
    "materialNameAr": "مادة",
    "kind": "Drifted",
    "balanceId": "guid",
    "cachedQuantity": 12.0,
    "ledgerQuantity": 10.0,
    "difference": -2.0,
    "movementCount": 3,
    "balanceRowVersion": 4,
    "lastMovementPostedAtUtc": "2026-12-14T12:00:00Z"
  }],
  "page": 1,
  "pageSize": 25,
  "totalItems": 1,
  "totalPages": 1,
  "summary": {
    "totalKeysCompared": 5,
    "matchedCount": 4,
    "mismatchCount": 1,
    "negativeLedgerSumCount": 0,
    "orphanZeroCount": 0
  }
}
```

`kind` is a JSON string enum: `Drifted`, `MissingCacheRow`,
`OrphanCacheRow`, or `NegativeLedgerSum`. Orphan-zero rows are not mismatches
and are omitted from items; their count is included only in summary.
`NegativeLedgerSum` is visible but cannot be repaired by this API.

## CSV

`GET /api/v1/inventory/balances/mismatches/export?warehouseId={guid}&materialId={guid}&format=csv`

Uses the same filters and permission scope as preview; exports mismatches only,
with Arabic column labels and CSV-safe escaping. The existing maximum export
limit is 10,000 rows. An over-limit result fails explicitly; it is never
silently truncated. The response is a CSV attachment.

## Repair

`POST /api/v1/inventory/balances/repair`

Both permissions must be assigned for the same warehouse scope. Requests must
contain 1–200 unique material keys from exactly one warehouse, a nonblank
`reason` of at most 500 characters, and `confirmed: true`.

```json
{
  "items": [{
    "warehouseId": "guid",
    "materialId": "guid",
    "kind": "Drifted",
    "expectedCachedQuantity": 12.0,
    "expectedRowVersion": 4,
    "expectedLedgerQuantity": 10.0
  }],
  "reason": "سبب موثق للإصلاح",
  "confirmed": true
}
```

For a missing cache row, `expectedCachedQuantity` and `expectedRowVersion` are
both `null`. The backend derives the actor exclusively from authenticated
`IUserContext`; clients must not send an actor ID. It rechecks row version,
cache quantity, mismatch kind and ledger sum under the transaction's key locks.
Any stale item rejects the entire batch (`409 INVENTORY_BALANCES_REPAIR_STALE_PREVIEW`).
Negative ledger sums are not repairable. Success returns per-item before/after
quantities and the new row version. The repair updates only selected cache rows,
never stock movements; audit data includes the authenticated actor and reason.
