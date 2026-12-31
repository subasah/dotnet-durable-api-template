# dotnet-durable-api-template (`SubaSah.Templates.DurableApi`)

A .NET 10 `dotnet new` template shipping a production-grade durable asynchronous CSV import vertical slice with PostgreSQL `SKIP LOCKED` work claiming, lease-generation fencing, crash-resume checkpoints, cooperative cancellation, OpenTelemetry `ActivityLink` trace correlation, schema compatibility probes, and strict CI/security gates.

## What the Template Generates

Running `dotnet new durable-api -n OrderService` generates a complete self-contained solution:

- `OrderService.sln`, `global.json` (pinning .NET SDK `10.0.405` with `VSTest` runner), `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`, `nuget.config`
- `src/OrderService.Domain`, `Application`, `Infrastructure`, `Api`, `Worker`, and `Migrator`
- `tests/ArchitectureTests`, `UnitTests`, `IntegrationTests`, and `E2ETests`
- `benchmarks/OrderService.Benchmark`
- `samples/csv/` (`valid.csv`, `invalid-header.csv`, `mixed-row.csv`, `oversize.csv`)
- `compose.yaml` and `docker/{api,worker,migrator}.Dockerfile`
- `docs/adr/`, `docs/architecture.md`, `docs/operations.md`, `docs/compatibility.md`
- `scripts/verify` and `.github/workflows/{ci,security}.yml` + `.github/dependabot.yml`

## Prerequisites

- .NET SDK `10.0.405`
- Docker and Docker Compose v2

## Install the Published Template

```bash
dotnet new install SubaSah.Templates.DurableApi@0.1.0
dotnet new durable-api -n OrderService
cd OrderService
```

## Five-Minute Local Run (Generated App)

```bash
dotnet restore OrderService.sln
docker compose up -d postgres otel-collector
dotnet run --project src/OrderService.Migrator -- --ConnectionStrings:Postgres="Host=localhost;Port=5432;Database=durableapi;Username=postgres;Password=postgres"

cd src/OrderService.Api
dotnet user-jwts create --claim tenant_id=tenant-a --scope orders.import
cd ../..

ConnectionStrings__Postgres="Host=localhost;Port=5432;Database=durableapi;Username=postgres;Password=postgres" dotnet run --project src/OrderService.Api &
ConnectionStrings__Postgres="Host=localhost;Port=5432;Database=durableapi;Username=postgres;Password=postgres" dotnet run --project src/OrderService.Worker &
```

## HTTP Contract Summary

- `POST /api/imports`: Bearer JWT (`tenant_id` + `orders.import`), `Idempotency-Key` (8-128 visible ASCII), `multipart/form-data` `file` (`sku,quantity,unit_price`, UTF-8, <= 1 MiB, <= 10,000 rows). Returns `202` with `Location` and `Retry-After: 2`, replays `202` on matching SHA-256, returns `409` on mismatch.
- `GET /api/operations/{id}`: Returns `200` `{ id, status, version, progress, result, error }`, `410` during tombstone retention, or `404` for unknown/purged/cross-tenant IDs.
- `GET /api/operations/{id}/errors`: Paginated 1-based row validation errors.
- `DELETE /api/operations/{id}`: Cooperative cancellation returning `202`.
- `GET /health/live` and `GET /health/ready`: Liveness and migration-gated readiness.

## Verification and Packaging

Run the repository verification suite (runs `content/DurableApi/scripts/verify`, packs the template, generates `OrderService` and `Contoso.Billing`, verifies workflows contain no author publish identity, and runs `scripts/verify` inside each generated project):

```bash
./scripts/verify
```

Create release artifacts (`artifacts/*.nupkg`, `SHA256SUMS.txt`, `sbom.spdx.json`):

```bash
./scripts/package
```

## Benchmark

See [content/DurableApi/benchmarks/DurableApi.Benchmark/Program.cs](content/DurableApi/benchmarks/DurableApi.Benchmark/Program.cs). Results depend on host hardware and Docker runtime and are only recorded when executed on target hardware.
