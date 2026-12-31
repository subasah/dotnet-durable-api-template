# Security Policy

## Reporting a Vulnerability

Please report security issues privately through GitHub Security Advisories or by contacting the repository maintainers directly. Do not open public issues with exploit details or credentials.

## Controls

- All business endpoints require a bearer JWT containing `tenant_id` and `orders.import` scope.
- Production mode requires `JWT_AUTHORITY` and `JWT_AUDIENCE` environment configuration and defaults `RequireHttpsMetadata` to `true`.
- NuGet package auditing (`NuGetAuditMode=all`) treats high and critical vulnerabilities (`NU1903`, `NU1904`) as build errors.
- CI runs CodeQL, Gitleaks, and Trivy filesystem/container scans.
