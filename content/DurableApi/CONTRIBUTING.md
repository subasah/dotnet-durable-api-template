# Contributing

1. Ensure .NET SDK `10.0.405` (pinned in `global.json`) and Docker are installed.
2. Run `./scripts/verify` locally before opening a pull request.
3. All code must pass `dotnet format --verify-no-changes`, analyzer checks (`Meziantou.Analyzer`, `SonarAnalyzer.CSharp`, `ReferenceTrimmer`), `ArchitectureTests`, `UnitTests`, `IntegrationTests`, and `E2ETests`.
4. Any schema change must include an EF Core migration, update `docs/compatibility.md`, and pass `SchemaCompatibilityProbeTests`.
