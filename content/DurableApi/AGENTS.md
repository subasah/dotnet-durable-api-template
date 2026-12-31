# Repository Agent Guidelines

- Target stack: .NET 10, C#, ASP.NET Core minimal APIs, EF Core, Npgsql, PostgreSQL, OpenTelemetry.
- Never call `Database.Migrate()` on startup in `Api` or `Worker`. All schema updates run via `DurableApi.Migrator`.
- Never depend on EF Core, Npgsql, ASP.NET Core, or OpenTelemetry from `DurableApi.Domain`.
- Keep command handlers `sealed` and keep public HTTP contracts separate from EF entities.
- Never bypass `TreatWarningsAsErrors`, `NuGetAudit`, or `ArchitectureTests`.
- Run `./scripts/verify` before committing or proposing changes.
