# Schema Compatibility and Upgrade Policy

## Philosophy: Application Rollback Is Not Schema Rollback

Rolling back an application deployment (`Api` or `Worker`) to an earlier binary version does **not** automatically roll back PostgreSQL schema migrations. Running `Down()` migrations in production risks dropping columns or tables containing live data.

Therefore, every schema migration must be **expand-compatible** so the previous application binary (`N-1`) and the new application binary (`N`) can both operate safely against the upgraded database during rolling deployments and emergency application rollbacks.

## Checked-In Previous-Schema Fixture

- `tests/IntegrationTests/Fixtures/previous-schema-v0.sql` captures the `v0` (`20260101000000_InitialSchema`) schema.
- `20260102000000_AddOperationMetadataAndRetryCount` (`v1`) demonstrates an expand-only migration:
  - Adds `checksum_algorithm` (`varchar(16) NOT NULL DEFAULT 'sha256'`) to `import_operations`.
  - Adds `retry_count` (`integer NOT NULL DEFAULT 0`) to `import_work_items`.

## Executable Compatibility Probes

`SchemaCompatibilityProbeTests` runs against a real PostgreSQL instance on every test pass:
1. Initializes a clean database with `previous-schema-v0.sql`.
2. Seeds `v0` operations and work items using only `v0` columns.
3. Applies current EF Core migrations (`v0` -> `v1`).
4. Runs **previous-contract read and write probes** (reads the `v0` row and inserts new rows omitting `v1` columns, verifying database defaults populate them).
5. Runs **current-contract read and write probes** (reads the `v0` seeded row through `ImportDbContext` and executes a full `v1` import + worker cycle).
6. Executes an **intentionally breaking probe** (dropping `declared_row_count` in an isolated database) and asserts the `v0` probe fails with `PostgresException`.

## Breaking Changes Policy

If a future change genuinely requires removing or renaming a column or changing a constraint incompatibly:
1. Ship an expand release first that writes both representations and stops reading the legacy column.
2. Wait until all `N-1` `Api` and `Worker` instances are retired.
3. Only in a subsequent contract migration, drop the legacy column and update `previous-schema-v0.sql` + document the breaking boundary here.
