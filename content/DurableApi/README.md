# DurableApi

Production-grade .NET 10 durable asynchronous CSV import service built with ASP.NET Core minimal APIs, EF Core, Npgsql, PostgreSQL, an out-of-process worker, and OpenTelemetry.

## What This Project Includes

- `src/DurableApi.Domain`: Pure domain model (`ImportOperation` state machine, CSV intake/row validation, `IdempotencyKey`, lease guards).
- `src/DurableApi.Application`: Ports and sealed command/query handlers (`SubmitImportCommandHandler`, `ProcessImportWorkCommandHandler`, etc.) plus public response contracts.
- `src/DurableApi.Infrastructure`: EF Core `ImportDbContext`, PostgreSQL `SKIP LOCKED` work claiming, idempotent row persistence, readiness health checks, and OpenTelemetry `ActivityLink` correlation.
- `src/DurableApi.Api`: Minimal API HTTP endpoints, JWT bearer authentication, `ProblemDetails`, OpenAPI, and `/health/live` + `/health/ready`.
- `src/DurableApi.Worker`: Dedicated background worker host claiming leases, heartbeating, checkpointing chunks, and committing terminal state.
- `src/DurableApi.Migrator`: Dedicated migration runner. Neither `Api` nor `Worker` calls `Database.Migrate()` on startup.
- `tests/`: `ArchitectureTests` (`TngTech.ArchUnitNET.xUnitV3`), `UnitTests` (`NSubstitute`), `IntegrationTests` (Testcontainers PostgreSQL + `Respawn` + `WebApplicationFactory`), and `E2ETests` (`docker compose` stack).
- `benchmarks/DurableApi.Benchmark`: Synthetic CSV throughput and restart-recovery benchmark.
- `docs/`: ADRs (`docs/adr/`), `docs/architecture.md`, `docs/operations.md`, and `docs/compatibility.md`.

## Prerequisites

- .NET SDK `10.0.405` (pinned in `global.json`)
- Docker and Docker Compose v2

## Five-Minute Local Run

1. Restore packages and generate/verify lock files:

```bash
dotnet restore DurableApi.sln
```

2. Run PostgreSQL and the OpenTelemetry collector via Docker Compose, or run the full containerized stack:

```bash
docker compose up -d postgres otel-collector
dotnet run --project src/DurableApi.Migrator -- --ConnectionStrings:Postgres="Host=localhost;Port=5432;Database=durableapi;Username=postgres;Password=postgres"
```

3. Create a development JWT in `src/DurableApi.Api`:

```bash
cd src/DurableApi.Api
dotnet user-jwts create --claim tenant_id=tenant-a --scope orders.import
```

4. Start the API and Worker in separate terminals (with `ConnectionStrings__Postgres` pointing at PostgreSQL):

```bash
ConnectionStrings__Postgres="Host=localhost;Port=5432;Database=durableapi;Username=postgres;Password=postgres" dotnet run --project src/DurableApi.Api
ConnectionStrings__Postgres="Host=localhost;Port=5432;Database=durableapi;Username=postgres;Password=postgres" dotnet run --project src/DurableApi.Worker
```

5. Submit a sample CSV (`samples/csv/mixed-row.csv`) with the generated bearer token and `Idempotency-Key` (8-128 visible ASCII chars):

```bash
curl -i -X POST http://localhost:5000/api/imports \
  -H "Authorization: Bearer <TOKEN>" \
  -H "Idempotency-Key: local-demo-0001" \
  -F "file=@samples/csv/mixed-row.csv"
```

## HTTP Contract

All `/api/*` endpoints require a bearer JWT containing `tenant_id` and scope `orders.import` (`401` if missing or invalid). Operations are isolated per tenant (`404` for cross-tenant lookups).

- `POST /api/imports`: `multipart/form-data` with single field `file` (`sku,quantity,unit_price`, UTF-8, <= 1 MiB, <= 10,000 data rows) and `Idempotency-Key`. Returns `202 Accepted` with `Location: /api/operations/{id}` and `Retry-After: 2`. Same tenant + key + SHA-256 replays `202` with the original operation; same tenant + key + different bytes returns `409 Conflict`.
- `GET /api/operations/{id}`: Returns `200` with `{ id, status, version, progress, result, error }`, `410` during tombstone window after retention expiry, or `404`.
- `GET /api/operations/{id}/errors?page=1&pageSize=100`: Paginated 1-based row validation errors (`rowNumber`, `code`, `message`).
- `DELETE /api/operations/{id}`: Requests cooperative cancellation and returns `202` with the current operation. Terminal states (`succeeded`, `failed`, `cancelled`) are immutable.
- `GET /health/live` & `GET /health/ready`: Liveness and readiness probes (`503` when PostgreSQL is unreachable or migrations are pending).

## Row Validation Rules

- `sku`: required, 1-64 chars matching `[A-Za-z0-9._-]`, unique within a file (duplicates after first occurrence become row errors).
- `quantity`: integer `1..100000`.
- `unit_price`: decimal `> 0` and `<= 1000000` with at most 4 fractional digits.
- Invalid rows are persisted without aborting the file; an operation finishes as `succeeded` even when all rows are rejected.

## Verification

Run the full quality gate suite (restore, vulnerability scan, formatting, Release build with analyzers, architecture tests, unit tests, integration tests, >= 80% line & >= 80% branch coverage gates, and Docker Compose E2E tests):

```bash
./scripts/verify
```

## Benchmark

Run the synthetic throughput and crash-recovery benchmark:

```bash
dotnet run --project benchmarks/DurableApi.Benchmark -c Release -- benchmark-results.json
```
