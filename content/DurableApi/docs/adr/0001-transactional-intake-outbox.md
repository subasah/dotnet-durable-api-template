# ADR 0001: Commit Work Record in the Same Transaction as the 202 Response

## Status
Accepted

## Context
The HTTP intake endpoint (`POST /api/imports`) validates CSV headers, file encoding, size, and row limits, then returns `202 Accepted` with a `Location` header pointing to `/api/operations/{id}`.

If the operation metadata, uploaded payload, and worker queue entry were written in separate operations (for example, committing the operation row first and publishing a message to an external broker or separate queue table afterward):
- A crash or network failure between the database commit and the enqueue step leaves an orphaned `queued` operation that a worker never claims.
- Retrying after a lost `202` response could enqueue duplicate work or observe inconsistent state.

## Decision
Persist the `import_operations` row, the `import_payloads` bytes, and the `import_work_items` queue record in a **single PostgreSQL ACID transaction** using `INSERT ... ON CONFLICT (tenant_id, idempotency_key) DO NOTHING RETURNING id` before returning `202 Accepted`.

## Consequences
- **Atomicity**: Every `202 Accepted` response is backed by a durable operation, payload, and claimable work item. No dual-write window exists.
- **Idempotency under lost responses**: Retrying with the same `Idempotency-Key` and identical SHA-256 returns the original operation without creating duplicate work; retrying with different payload bytes returns `409 Conflict`.
- **Trade-off**: All intake state resides in PostgreSQL. High-throughput multi-megabyte payloads would eventually motivate moving raw bytes to object storage while still recording the immutable blob reference in the same transaction.
