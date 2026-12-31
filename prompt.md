ROLE
You are a staff .NET engineer and OSS maintainer. Implement the repository described below end to end in an authorized fresh checkout. This is an implementation assignment, not a request for a plan. Do not create a remote repository, publish to NuGet, push tags, change credentials, or deploy. Produce reviewable local commits and release workflows for the maintainer. Never claim a check passed unless you ran it and recorded the exit code.

TARGET
- GitHub repository name: subasah/dotnet-durable-api-template
- NuGet package ID: SubaSah.Templates.DurableApi
- Template short name: durable-api
- sourceName token: DurableApi
- First release version: 0.1.0
- Stack: .NET 10, C#, ASP.NET Core minimal APIs, EF Core, Npgsql, PostgreSQL, a separate worker process, OpenTelemetry

WHY THIS TEMPLATE EXISTS
A starter that only builds locally does not show whether an import survives a lost HTTP response, a worker restart, or a schema change. Microsoft documents the asynchronous request-reply pattern: a client that loses the 202 response cannot tell whether the server accepted the work, and a naive retry can enqueue the same work twice. EF Core can also apply a migration successfully while breaking the previous application version. This template must be a working import service that demonstrates those failure modes and ships the tests that catch them.

Read these before coding and confirm current behavior:
- Asynchronous request-reply: https://learn.microsoft.com/en-us/azure/architecture/patterns/asynchronous-request-reply
- HTTP 202 and Retry-After: https://www.rfc-editor.org/rfc/rfc9110.html
- EF Core applying migrations: https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying
- EF Core managing migrations and data loss: https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/managing
- PostgreSQL SKIP LOCKED: https://www.postgresql.org/docs/current/sql-select.html
- dotnet new template packages: https://learn.microsoft.com/en-us/dotnet/core/tutorials/cli-templates-create-template-package
- Template authoring: https://learn.microsoft.com/en-us/dotnet/core/tools/templates
- NuGet Trusted Publishing: https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing
- xUnit v3: https://xunit.net/docs/getting-started/v3/getting-started
- dotnet test runners: https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-test
- Code coverage: https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-code-coverage
- WebApplicationFactory: https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/test-min-api?view=aspnetcore-10.0
- Local JWTs: https://learn.microsoft.com/en-us/aspnet/core/security/authentication/jwt-authn?view=aspnetcore-10.0
- OpenTelemetry in .NET: https://learn.microsoft.com/en-us/dotnet/core/diagnostics/observability-otlp-example
- Testcontainers PostgreSQL: https://dotnet.testcontainers.org/modules/postgres/
- NuGet audit: https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages
- Artifact attestations: https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/use-artifact-attestations

DIFFERENTIATION
Do not clone a generic clean-architecture boilerplate. Ship one vertical slice that a developer can run, break, and trust:
1. Validate a bounded CSV of order lines.
2. Accept the import as a durable operation.
3. Process it in a worker that can crash and resume.
4. Persist row-level errors and one immutable result.
5. Prove the previous schema and the new schema with executable probes.

Keep the template usable with only released NuGet packages. Do not depend on unpublished sibling repositories.

REPOSITORY LAYOUT
Create:
- DurableApi.sln
- global.json pinning a .NET 10 SDK feature band that exists on the machine and in CI. Record the exact SDK version used.
- Directory.Build.props, Directory.Packages.props, .editorconfig, nuget.config
- src/DurableApi.Domain
- src/DurableApi.Application
- src/DurableApi.Infrastructure
- src/DurableApi.Api
- src/DurableApi.Worker
- src/DurableApi.Migrator
- tests/ArchitectureTests
- tests/UnitTests
- tests/IntegrationTests
- tests/E2ETests
- templates packaging project: pack/SubaSah.Templates.DurableApi.csproj
- content/DurableApi/.template.config/template.json
- samples/csv with valid, invalid-header, mixed-row, and oversize fixtures
- docs/adr with at least two ADRs
- docs/operations.md, docs/architecture.md, docs/compatibility.md
- scripts/verify and scripts/package
- .github/workflows/ci.yml, security.yml, release.yml
- .github/dependabot.yml
- AGENTS.md, README.md, CONTRIBUTING.md, SECURITY.md, CHANGELOG.md, RELEASING.md, LICENSE (MIT)

The pack project is not part of the generated application. The generated application is the content under content/DurableApi, including its tests, workflows, Dockerfiles, docs, and sample CSV files.

ARCHITECTURE
Use Clean Architecture with one vertical slice for imports.
- Domain: order-line rules, operation state machine, idempotency equivalence. No EF Core, ASP.NET Core, Npgsql, or OpenTelemetry packages.
- Application: use cases and ports. Depends only on Domain.
- Infrastructure: EF Core, PostgreSQL, leases, CSV storage adapter, clock. Implements application ports.
- Api: HTTP endpoints, authentication, ProblemDetails, OpenAPI. Calls application use cases. Must not reference repositories or DbContext directly.
- Worker: claims work, executes the import, heartbeats the lease, commits results.
- Migrator: applies EF migrations explicitly. The API and worker must not call Database.Migrate() on startup in Production.
- Composition roots live only in Api, Worker, and Migrator.

Public HTTP responses are contracts, not EF entities.

HTTP CONTRACT
All business endpoints require a bearer JWT. The token must contain tenant_id and the scope orders.import. Missing or invalid credentials return 401. A valid token for another tenant returns 404 for that tenant's operation, never 403 with existence details.

POST /api/imports
- multipart/form-data with one CSV file field named file
- required header Idempotency-Key, 8 to 128 visible ASCII characters
- CSV header must be exactly: sku,quantity,unit_price
- limits: at most 1 MiB and at most 10000 data rows
- reject the whole file with 400 and ProblemDetails when the header, encoding, size, or row limit is invalid
- accept the file with 202 when the header is valid, even if some later rows will fail validation
- response headers: Location: /api/operations/{id} and Retry-After: 2
- same tenant + same Idempotency-Key + same SHA-256 of the file bytes returns the original operation and 202
- same tenant + same Idempotency-Key + different file bytes returns 409
- the same key in another tenant is a different operation
- persist the operation, the uploaded bytes or a durable blob reference, and the work record in one database transaction before returning 202

GET /api/operations/{id}
- 200 with { id, status, version, progress, result, error }
- status is one of: queued, running, cancel_requested, succeeded, failed, cancelled
- version is a monotonically increasing integer
- terminal states are succeeded, failed, and cancelled, and they are immutable
- polling may skip intermediate states
- progress contains processedRows, acceptedRows, rejectedRows
- result is present only for succeeded and contains acceptedRows, rejectedRows, and a stable result id
- error is present only for failed and contains a stable code with no file contents

GET /api/operations/{id}/errors
- paginated row errors: rowNumber, code, message
- row numbers are 1-based data rows, excluding the header

DELETE /api/operations/{id}
- requests cancellation and returns 202 with the current operation
- cancellation is cooperative
- if the worker has already committed success, the operation stays succeeded
- a second cancel on a terminal operation returns the terminal operation

Retention:
- completed operations remain readable for a documented window
- after expiry, a known expired id returns 410 during tombstone retention, then 404
- unknown ids return 404
- client disconnect does not cancel the operation

Row rules:
- sku: required, 1 to 64 characters, letters, digits, dot, underscore, hyphen
- quantity: integer from 1 to 100000
- unit_price: decimal with at most 4 fractional digits, greater than 0 and at most 1000000
- duplicate sku values in one file are row errors after the first occurrence
- invalid rows are stored and do not abort the rest of the file
- the operation succeeds when processing finishes, including when every row was rejected; the result records the counts

WORKER AND DATABASE
Use PostgreSQL only. Do not substitute SQLite or the EF in-memory provider.
Claim work with a transaction and SELECT ... FOR UPDATE SKIP LOCKED.
Each claim writes lease_owner, lease_expires_at, and increments lease_generation.
The worker heartbeats before lease expiry.
A worker may commit a result only when its lease_generation still matches.
If the worker process dies, another worker reclaims the row after lease expiry and resumes from the last committed row checkpoint.
Processing the same row twice must not create duplicate accepted order lines. Use a unique constraint on tenant_id, operation_id, and row_number, or an equivalent idempotent write.
External side effects are at-least-once. Document that exactly-once external delivery is not provided.
Use TimeProvider. Tests control time; production uses the system clock.
Store the W3C traceparent from the accepting HTTP request on the operation. The worker starts a processing span linked to that context. Do not pretend the worker span is a child of a request that has already ended.
Emit OpenTelemetry traces and metrics for submit, claim, row failure, completion, and cancellation. Export OTLP when an endpoint is configured. Tests use an in-memory or local collector and assert the submit span and the worker span share the trace id through the stored context and link.

AUTHENTICATION AND LOCAL RUN
Production configuration requires JWT authority, audience, and HTTPS metadata settings from environment variables. No secrets in source, appsettings committed files, or the template package.
Development may use dotnet user-jwts. Document:
dotnet user-jwts create --claim tenant_id=tenant-a --scope orders.import
Tests use a test authentication handler that is registered only by the test host. There is no production fallback identity.
Provide compose.yaml for PostgreSQL, migrator, API, worker, and an OpenTelemetry collector. Health endpoints: /health/live and /health/ready. Ready fails when PostgreSQL is unreachable or required migrations are pending.
Provide a Dockerfile for the API, worker, and migrator. Pin base image digests or document the tag and the digest observed at build time.

TEMPLATE PACKAGING
template.json must include:
- identity SubaSah.Templates.DurableApi.CSharp
- name Durable API
- shortName durable-api
- sourceName DurableApi
- preferNameDirectory true
- classifications including Web, API, Cloud
- default name DurableApi
The pack project must set:
- PackageId SubaSah.Templates.DurableApi
- PackageType Template
- TargetFramework net10.0
- IncludeContentInPack true
- IncludeBuildOutput false
- ContentTargetFolders content
- NoDefaultExcludes true
- PackageLicenseExpression MIT
- PackageReadmeFile README.md and include the README
- RepositoryUrl, PublishRepositoryUrl true
- Authors, Description, PackageTags
Include .gitignore, .editorconfig, .github, and other dotfiles. Exclude bin, obj, TestResults, coverage, .env, user secrets, and machine-local files.
Generating with -n OrderService must replace DurableApi in project names, namespaces, solution, Docker image names, and docs. Reject names that are not valid C# identifiers.
After generation, packages.lock.json files must match the generated project names. Either omit lock files from the template and generate them with a documented restore, or run a post-action that restores and rewrites them. Locked-mode restore in CI must succeed on a freshly generated project.
Do not include the author's NuGet credentials, GitHub tokens, or release environment names that imply the consumer can publish as SubaSah.

QUALITY GATES
Use the latest compatible stable packages and commit central package versions. At implementation time, re-check NuGet rather than trusting these observed versions from 31 Dec 2026: TngTech.ArchUnitNET.xUnitV3 0.13.5, Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4 line, Testcontainers.PostgreSql 4.17.0, Respawn 7.0.0, coverlet.collector 10.1.1, xunit.v3 4.0.4, Microsoft.TemplateEngine.Authoring.Tasks 10.0.405.

Compiler and analysis:
- nullable enable
- TreatWarningsAsErrors true
- NuGetAudit true, NuGetAuditMode all
- treat NU1903 and NU1904 as errors
- Meziantou.Analyzer, SonarAnalyzer.CSharp, and ReferenceTrimmer where applicable
- dotnet format --verify-no-changes
- dotnet list package --vulnerable --include-transitive

Tests:
- xUnit v3 with the VSTest runner so coverlet.collector can emit Cobertura. Set global.json test runner to VSTest explicitly. Do not mix Microsoft.Testing.Platform coverage flags with VSTest.
- Architecture tests use TngTech.ArchUnitNET.xUnitV3.
- Unit tests use NSubstitute only at ports.
- Coverage is collected with --collect:"XPlat Code Coverage" and Cobertura output.
- Enforce at least 80 percent line coverage AND at least 80 percent branch coverage on handwritten production code. Fail if the report is missing, empty, or omits a production assembly. Do not average the two numbers into one gate.
- Architecture tests must discover production assemblies and fail if discovery is empty.
- Include one deliberately invalid architecture fixture, kept out of the production build, and a test that asserts the expected rule failure.

Required architecture rules:
- Domain has no reference to Infrastructure, Api, Worker, EF Core, Npgsql, or ASP.NET Core.
- Application does not reference Infrastructure, Api, or Worker.
- Api and Worker do not reference each other.
- Endpoint types do not depend on DbContext or repository implementations.
- No cycles between production projects.
- Command handlers are sealed.
- Public response types are not EF entity types.

Unit tests, deterministic and without Docker:
- CSV header, quoting, encoding, size, and row limits
- row validation and duplicate sku
- idempotency equivalence
- operation state transitions, including illegal transitions out of terminal states
- lease generation checks
- cancellation versus completion

Integration tests with a real PostgreSQL Testcontainer:
- migrations apply to an empty database
- Respawn resets committed state between tests
- WebApplicationFactory covers auth, 202, idempotent replay, 409, tenant isolation, row errors, and cancellation
- two worker processes race to claim one operation and only one lease generation can commit
- a stale worker commit is rejected
- restart after a crash resumes without duplicating accepted rows
- upgrade from a checked-in previous-schema fixture: seed previous data, apply current migrations, and run read and write probes for both the previous contract and the current contract. If a change is intentionally breaking, the probe must fail and the compatibility doc must say so.

E2E tests:
- docker compose up the compiled API, worker, migrator, PostgreSQL, and collector
- wait on health checks with a bounded timeout
- submit a mixed CSV, poll to a terminal state, assert persisted counts and row errors
- kill the worker during processing, start it again, and assert one result
- replay the same Idempotency-Key and assert the same operation id
- assert trace correlation from the stored context
- collect redacted logs and always tear the stack down
- do not intercept HTTP in the E2E journey

Template consumer tests:
- pack the template
- install the local nupkg into an isolated DOTNET_CLI_HOME or equivalent
- generate OrderService and Contoso.Billing
- run scripts/verify inside each generated project
- uninstall the template package afterwards
- fail if generated workflows still contain the author's publish identity

CI/CD
scripts/verify runs format, analyzers, Release build, architecture tests, unit tests with both coverage gates, integration tests, and E2E tests.
scripts/package creates artifacts/, packs the template once, inspects the nupkg, installs it, generates a project, and writes SHA-256 checksums and an SBOM.

ci.yml:
- on pull_request, push to main, and workflow_call
- contents: read
- locked restore, static analysis, build, architecture and unit tests, integration tests, E2E tests, template consumer test
- upload test results, coverage, and redacted logs even on failure
- a final required job fails if any mandatory job failed, was skipped, or produced no tests

security.yml:
- on pull_request, push to main, weekly schedule, and workflow_call
- CodeQL for C#
- Gitleaks with full history
- Trivy filesystem scan and image scans for every Dockerfile
- fail on high or critical findings unless a dated exception is documented
- pin third-party actions to full commit SHAs
- run actionlint

release.yml:
- on push of tags matching v*.*.*
- verify the tag is SemVer and the commit is on main
- call the same verification and security workflows
- build the nupkg once in a job without id-token permission
- attest the package
- publish job uses environment release, contents: read, id-token: write
- download the already verified nupkg; do not rebuild
- request the NuGet key immediately before push
- create the GitHub Release only after a successful push
- support workflow_dispatch dry run that verifies and packs but does not publish or tag
- do not assume a tag created by GITHUB_TOKEN will trigger another workflow

Dependabot covers nuget and github-actions.

DOCUMENTATION
README: what the template generates, prerequisites, five-minute local run, the HTTP contract, how to run scripts/verify, and how to install the published template after release.
docs/operations.md: idempotency, leases, cancellation races, retention, and what is not guaranteed.
docs/compatibility.md: previous-schema fixture, probes, and rollback limits. Application rollback is not schema rollback.
ADRs:
1. Why the work record is committed in the same transaction as the 202 response.
2. Why VSTest plus coverlet is used instead of Microsoft.Testing.Platform for this release.
Include a third ADR if you reject a broker, Redis, or runtime migrations.

BENCHMARK
Add a runnable benchmark that submits a fixed synthetic CSV, records worker throughput and restart recovery time, and writes JSON with commit, SDK, CPU, row count, warmup, and repetitions. Do not invent numbers in the README. If the benchmark was not run, say so.

HANDOFF
Run every applicable command. Return:
- file map
- exact commands and exit codes
- coverage line and branch percentages
- artifact paths and checksums
- known limitations
- anything blocked, including missing Docker
Do not publish. Write RELEASING.md with the owner procedure below, and do not execute it.

OWNER RELEASE PROCEDURE TO DOCUMENT, NOT EXECUTE
1. Confirm the GitHub repository subasah/dotnet-durable-api-template exists and main is protected.
2. On nuget.org, open Trusted Publishing and add a policy: repository owner subasah, repository dotnet-durable-api-template, workflow release.yml, environment release, package glob SubaSah.Templates.DurableApi. Allow new packages for the first release.
3. Set the GitHub Actions variable NUGET_USER to the nuget.org profile name, not the email address.
4. Run scripts/verify and scripts/package from a clean checkout.
5. After review, create an annotated tag v0.1.0 on the verified main commit and push that tag.
6. The release workflow exchanges GitHub OIDC for a temporary NuGet key and pushes the verified nupkg.
7. Verify the package on nuget.org, then run: dotnet new install SubaSah.Templates.DurableApi@0.1.0
8. Generate a fresh project and run its scripts/verify.
If a release is wrong, do not move the tag. Unlist or deprecate according to NuGet rules and publish a new patch version.