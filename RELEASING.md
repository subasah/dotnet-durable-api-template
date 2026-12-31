# Releasing `SubaSah.Templates.DurableApi`

## Owner Release Procedure

1. Confirm the GitHub repository `subasah/dotnet-durable-api-template` exists and `main` is protected.
2. On nuget.org, open **Trusted Publishing** and add a policy:
   - Repository owner: `subasah`
   - Repository: `dotnet-durable-api-template`
   - Workflow: `release.yml`
   - Environment: `release`
   - Package glob: `SubaSah.Templates.DurableApi`
   - Allow new packages for the first release.
3. Set the GitHub Actions variable `NUGET_USER` to the nuget.org profile name (not the email address).
4. Run `./scripts/verify` and `./scripts/package` from a clean checkout.
5. After review, create an annotated tag `v0.1.0` on the verified `main` commit and push that tag:
   ```bash
   git tag -a v0.1.0 -m "Release v0.1.0"
   git push origin v0.1.0
   ```
6. The `release.yml` workflow verifies SemVer + `main` ancestry, runs CI and security workflows, packs once, attests provenance, exchanges GitHub OIDC for a temporary NuGet key in the `release` environment, pushes the verified `.nupkg`, and creates the GitHub Release after a successful push.
7. Verify the package on nuget.org, then run:
   ```bash
   dotnet new install SubaSah.Templates.DurableApi@0.1.0
   ```
8. Generate a fresh project and run its `./scripts/verify`.

## Broken Releases

If a release is wrong, **do not move the tag**. Unlist or deprecate the broken version according to NuGet rules and publish a new patch version.
