# Changelog

All notable changes to this project are documented in this file.

## [0.1.0] - 2026-12-31

- Initial durable asynchronous CSV import vertical slice on .NET 10 and PostgreSQL.
- Transactional intake + `SKIP LOCKED` lease claiming + `lease_generation` fencing + crash recovery checkpoints.
- Cooperative cancellation, retention tombstones (`410` -> `404`), and OpenTelemetry `ActivityLink` trace correlation.
- Explicit `Migrator`, readiness health checks, schema compatibility probes, and full CI/security workflows.
