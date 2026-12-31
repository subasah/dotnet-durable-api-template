# ADR 0002: Use VSTest and Coverlet Instead of Microsoft.Testing.Platform

## Status
Accepted

## Context
Starting with .NET 10 SDK and `xunit.v3` 4.x, `xunit.v3` defaults to Microsoft.Testing.Platform (MTP), which compiles test assemblies as standalone executables and deprecates the legacy VSTest MSBuild target unless opted out.

However, our CI quality gates require:
- Standard `dotnet test --collect:"XPlat Code Coverage"` emitting Cobertura XML reports via `coverlet.collector`.
- Uniform runner behavior across `ArchitectureTests` (`TngTech.ArchUnitNET.xUnitV3`), `UnitTests`, `IntegrationTests`, and `E2ETests`.
- Explicit prohibition on mixing MTP and VSTest runner flags in a single `global.json` / solution context.

## Decision
Explicitly configure `"test": { "runner": "VSTest" }` in `global.json`, set `<IsTestingPlatformApplication>false</IsTestingPlatformApplication>` and `<UseMicrosoftTestingPlatformRunner>false</UseMicrosoftTestingPlatformRunner>` in `tests/Directory.Build.props`, and use `xunit.v3.mtp-off` alongside `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, and `coverlet.collector`.

## Consequences
- **Reliable Cobertura coverage**: `coverlet.collector` emits deterministic `coverage.cobertura.xml` reports parsed by the line and branch coverage gates in `scripts/verify`.
- **Reversibility**: Once MTP coverage tooling and `ArchUnitNET` natively align without VSTest bridging in a future .NET SDK / ecosystem release, switching requires updating `global.json`, `tests/Directory.Build.props`, and package references to `xunit.v3` with MTP coverage extensions.
