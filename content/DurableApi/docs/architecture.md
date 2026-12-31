# Architecture

`DurableApi` implements Clean Architecture around a single durable import vertical slice.

## Projects and Dependencies

- `DurableApi.Domain`: Pure C# domain model (`ImportOperation` state machine, `IdempotencyKey`, `CsvParser`, `OrderLineValidator`, `LeaseGuard`). Zero references to EF Core, Npgsql, ASP.NET Core, or OpenTelemetry.
- `DurableApi.Application`: Sealed command/query handlers (`SubmitImportCommandHandler`, `GetOperationQueryHandler`, `GetOperationErrorsQueryHandler`, `CancelOperationCommandHandler`, `ProcessImportWorkCommandHandler`), public HTTP response contracts (`OperationContract`, `PagedRowErrorsContract`), and ports (`IImportRepository`, `IWorkerWorkRepository`, `IImportTelemetry`). Depends only on `DurableApi.Domain`.
- `DurableApi.Infrastructure`: EF Core `ImportDbContext`, PostgreSQL repositories (`ImportRepository`, `WorkerWorkRepository`), migrations, `PostgresMigrationHealthCheck`, and `ImportTelemetry` (`ActivitySource` + `Meter`).
- `DurableApi.Api`: Minimal API endpoints, JWT bearer authentication, `ProblemDetails`, OpenAPI, and `/health/live` + `/health/ready`. Calls Application handlers only; never references `DbContext` or repositories directly.
- `DurableApi.Worker`: Separate ASP.NET Core background worker host running `ImportWorkerService` and health endpoints. Does not reference `DurableApi.Api`.
- `DurableApi.Migrator`: Dedicated CLI host that applies EF Core migrations and exits.

## Request and Worker Flow

1. Client submits `POST /api/imports` with `Idempotency-Key` and CSV multipart file.
2. API validates intake limits (<= 1 MiB, valid UTF-8, exact header `sku,quantity,unit_price`, <= 10,000 rows), captures the W3C `traceparent`, and atomically writes `import_operations`, `import_payloads`, and `import_work_items` before returning `202 Accepted`.
3. Worker claims pending or expired leases with `FOR UPDATE SKIP LOCKED`, increments `lease_generation`, and starts an `import.process` span **linked** (`ActivityLink`) to the stored `traceparent` (never faking a parent-child span after the HTTP request ended).
4. Worker validates rows in chunks, heartbeats the lease, persists `accepted_order_lines` and `import_row_errors` idempotently, and commits terminal status (`succeeded`, `cancelled`, or `failed`) only while `lease_generation` matches.

## Automated Enforcement

`tests/ArchitectureTests` uses `TngTech.ArchUnitNET.xUnitV3` to verify layer boundaries, sealed handlers, absence of project cycles, endpoint isolation from `DbContext`/repositories, separation of contracts from EF entities, and includes a non-production invalid fixture test proving rule failures are caught.
