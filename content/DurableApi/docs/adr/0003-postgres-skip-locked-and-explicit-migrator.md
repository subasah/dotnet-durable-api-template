# ADR 0003: PostgreSQL SKIP LOCKED Leases and Explicit Migrator Instead of Broker, Redis, or Runtime Migrations

## Status
Accepted

## Context
An asynchronous import service needs durable work claiming, lease expiry recovery when a worker crashes, and predictable schema evolution across rolling deployments.

Adding RabbitMQ/Kafka or Redis for coordination introduces extra operational infrastructure, dual-write consistency problems, and non-transactional fencing between queue state and database checkpoints. Calling `Database.Migrate()` inside API or worker startup causes concurrent migration races during horizontal scaling and prevents zero-downtime readiness gating.

## Decision
1. **No separate broker or Redis**: Use PostgreSQL `SELECT ... FOR UPDATE OF wi SKIP LOCKED` over `import_work_items` paired with monotonically increasing `lease_generation` fencing tokens and idempotent row inserts (`ON CONFLICT (tenant_id, operation_id, row_number) DO NOTHING`).
2. **Explicit Migrator**: Run EF Core migrations exclusively in `DurableApi.Migrator` prior to starting `DurableApi.Api` and `DurableApi.Worker`. Neither `Api` nor `Worker` calls `Database.Migrate()`. Readiness (`/health/ready`) returns `503 Service Unavailable` when PostgreSQL is unreachable or `GetPendingMigrationsAsync()` is non-empty.

## Consequences
- **Minimal operational footprint**: Only PostgreSQL and an OpenTelemetry collector are required alongside the .NET processes.
- **Deterministic fencing**: Stale workers whose leases expired cannot overwrite newer checkpoints or complete an operation because every mutation verifies `lease_generation`.
- **Safe deployments**: Readiness checks prevent traffic from reaching pods whose schema assumptions do not match the database.
- **Throughput ceiling**: `SKIP LOCKED` polling scales well for moderate job volumes (thousands of imports/hour). Extremely high-frequency job dispatch would eventually warrant a dedicated queue after benchmarking.
