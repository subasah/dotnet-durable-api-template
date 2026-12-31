# Operations Guide

## Idempotency Semantics

- Every `POST /api/imports` requires `Idempotency-Key` (8 to 128 visible ASCII characters `0x21-0x7E`).
- Uniqueness is scoped by `(tenant_id, idempotency_key)` in PostgreSQL.
- Replaying the same tenant, key, and SHA-256 payload bytes returns `202 Accepted` with the existing operation ID and current state.
- Reusing the same key within the same tenant with different bytes returns `409 Conflict`.
- The same key in another tenant creates an independent operation.
- Client HTTP disconnection after uploading the payload does not cancel the operation.

## Leases, Fencing, and Crash Recovery

- Work items are claimed in a transaction using `SELECT ... FOR UPDATE OF wi SKIP LOCKED`.
- Claiming sets `lease_owner`, `lease_expires_at`, and increments `lease_generation`.
- The worker renews its lease via `HeartbeatLeaseAsync` before `Worker:LeaseSeconds` expires.
- Every chunk commit, cancellation, failure, and completion checks `WHERE operation_id = @id AND lease_generation = @gen AND state = 'leased'`. A stale worker whose lease expired and was reclaimed gets 0 rows affected and aborts immediately.
- If a worker process crashes mid-file, another worker reclaims the item after `lease_expires_at`, rebuilds seen-SKU state from prior rows up to `processed_rows`, and resumes from the last committed row checkpoint.
- `accepted_order_lines` and `import_row_errors` enforce unique constraints on `(tenant_id, operation_id, row_number)` with `ON CONFLICT DO NOTHING` so replayed chunks never create duplicate rows.

## Cooperative Cancellation Races

- `DELETE /api/operations/{id}` acquires a `FOR UPDATE` row lock on `import_operations` and transitions non-terminal operations to `cancel_requested`, returning `202 Accepted`.
- If the worker has already committed `succeeded` (or `failed` / `cancelled`), `DELETE` leaves the terminal state unchanged and returns it.
- Between chunks (and before final completion), the worker checks for `cancel_requested` and transitions to `cancelled` while preserving already-committed row progress.

## Retention and Tombstones

- Completed operations remain readable (`200 OK`) for `Retention:CompletedHours` (default 168 hours / 7 days).
- After `ExpiresAt` and before `TombstoneUntil` (`Retention:TombstoneHours`, default 168 hours), known operation IDs return `410 Gone`.
- After `TombstoneUntil` (or for unknown IDs / other tenants), endpoints return `404 Not Found`.

## Health Endpoints

- `GET /health/live`: Returns `200 OK` whenever the process is alive.
- `GET /health/ready`: Returns `200 OK` only when PostgreSQL is reachable and `GetPendingMigrationsAsync()` is empty; otherwise returns `503 Service Unavailable`.

## What Is Not Guaranteed

- **Exactly-once external side effects**: Database row writes inside PostgreSQL are idempotent, but if downstream external notifications, webhooks, or billing calls are added later, delivery is **at-least-once** across worker crash/retry boundaries unless consumers are themselves idempotent.
- **Real-time cancellation**: Cancellation is cooperative at chunk boundaries; a chunk already in flight finishes before `cancelled` is committed.
