# Template Repository Agent Guidelines

- Keep `content/DurableApi` as the single source of truth for the generated application.
- Never place author publish identities, `release.yml`, secrets, or `packages.lock.json` inside the generated template output.
- All third-party GitHub Actions in `.github/workflows/*.yml` must be pinned to full commit SHAs.
- Run `./scripts/verify` and `./scripts/package` after changes.
