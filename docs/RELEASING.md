# Releasing EF Micro

Packages are built and published only by the `ci` workflow (`.github/workflows/ci.yml`), never from a developer machine.

| Package | Contents |
|---|---|
| `Rarugitu.EfMicro` | Core library, with the source generator and analyzers under `analyzers/dotnet/cs` |
| `Rarugitu.EfMicro.SqlServer` | SQL Server provider (Microsoft.Data.SqlClient) |
| `Rarugitu.EfMicro.PostgreSql` | PostgreSQL provider (Npgsql) |

## Versioning

Versions are [SemVer 2.0](https://semver.org) with one rule on top: **the major version is the .NET major the packages target**, as with EF Core and `Microsoft.Extensions.*`.

| Target framework | Versions |
|---|---|
| `net10.0` | `10.x.y` |
| `net11.0` | `11.x.y` |

Within a major:
- **Minor** (`10.1.0`): new features, backward compatible.
- **Patch** (`10.0.1`): bug fixes only.
- **Breaking changes** wait for the next .NET major. Before the first stable `10.0.0`, prereleases (`10.0.0-preview.1`, `10.0.0-alpha.0.n`) may still change the API.

The version comes from git tags, via [MinVer](https://github.com/adamralph/minver):

| Commit | Version |
|---|---|
| tagged `v10.1.0` | `10.1.0` |
| tagged `v10.1.0-preview.2` | `10.1.0-preview.2` |
| 3 commits after `v10.1.0` | `10.1.1-alpha.0.3` |
| no tag yet | `10.0.0-alpha.0.<height>` |

The build enforces the major rule. `Directory.Build.targets` derives the minimum version from `TargetFramework`, and packing fails if a tag's major differs (for example a `v11.0.0` tag on code that targets `net10.0`).

Provider packages depend on the **exact** core version they were built with (`[10.1.0]`): the provider SPI is experimental, so mixing releases is not allowed. They also pass the core package's analyzers through, so an app that references only a provider still runs the source generator.

The database drivers follow the same rule: the 10.x packages depend on the driver majors EF Core 10 and its providers use (Npgsql 10.0.x, Microsoft.Data.SqlClient 6.1.x, as minimum versions), so an app that also references EF Core resolves one driver version. Move to newer driver majors only with the next .NET major.

The source generator and analyzers (`Rarugitu.EfMicro.Generator`, a `netstandard2.0` project) are versioned like the core package: the project sets `EfMicroPackageTargetFramework=net10.0`, and `Directory.Build.targets` applies the same minimum version and major check to it. **When the core moves to `net11.0`, change `EfMicroPackageTargetFramework` in the generator project as well**, or tag builds fail the major check.

## What CI does

On every push and pull request, the `ci` job:
1. builds and tests (PostgreSQL, SQL Server, a build of the libraries with the .NET 10 SDK, and the NativeAOT sample against PostgreSQL and SQL Server);
2. packs the three packages;
3. runs the **package smoke test** (`tests/PackageSmokeTest`): a fresh app references only `Rarugitu.EfMicro.PostgreSql` from the packed files, checks that the generator ran and that client code in a query fails the build (EFM1012), publishes with NativeAOT (warnings are errors) and queries PostgreSQL;
4. uploads the packages as the `packages` artifact.

The `publish` job runs only after `ci` passes, only in `rarugitu/ef-micro` (forks skip it), and only for:
- **a push to `main`** (a merged PR): publishes the prerelease, e.g. `10.0.1-alpha.0.3`;
- **a `v*` tag** whose commit is on `main`: publishes that exact version. A tag on another branch, or a tag that isn't a valid version, fails the job.

The job's `if:` condition skips publishing for pull requests and other branches. That condition is part of the workflow file, so a branch that edits the workflow can change it: only the `nuget` environment's deployment restriction (see [One-time setup](#one-time-setup)) keeps other branches from publishing. The restriction is in place (checked 2026-12-18); without it, "other branches never publish" would hold only for unmodified workflows.

Runs on `main` are never cancelled, but a newer queued `main` run replaces an older one that is still pending (one concurrency group per ref), so when several merges land at once only the latest queued commit gets a prerelease.

Third-party actions are pinned by commit SHA (the tag is in a comment). Update the SHA and the comment together.

## Making a release

1. Make sure the commit on `main` you want to release has a green `ci` run.
2. Move the analyzer rules from `src/Rarugitu.EfMicro.Generator/AnalyzerReleases.Unshipped.md` to `AnalyzerReleases.Shipped.md` in a PR, and merge it. `Shipped.md` already has a `## Release 10.0.0` section (it covers the `10.0.0-alpha.0.n` prereleases, because a release header can't carry a prerelease suffix): for `10.0.0`, add the unshipped rules to that section; for later releases, add a new `## Release x.y.z` section.
3. Tag the merged commit and push the tag:
   ```bash
   git fetch origin
   git tag -a v10.0.0 -m "EF Micro 10.0.0" origin/main
   git push origin v10.0.0
   ```
4. The tag's `ci` run builds, tests and publishes `10.0.0`. Packages show up on nuget.org after its validation and indexing, usually within minutes.
5. After the first stable release, set `<PackageValidationBaselineVersion>` in `Directory.Build.props` to the released version (and bump it with each release), so a breaking API change within the major fails the pack. Package validation currently checks only each package's own consistency.

Tag a prerelease the same way (`v10.0.0-preview.1`). Before `10.0.0`, also re-run the benchmarks ([benchmarks.md](benchmarks.md)).

Use a lower-case `v`: MinVer also accepts `V10.0.0`, which a `v*` tag ruleset doesn't cover.

## One-time setup

All of these are required unless marked optional. **Status (2026-12-18):** the `nuget` environment is restricted to `main` and `v*` tags, the nuget.org policy names the `nuget` environment, and the `v*` tag rulesets are active. Still open: the tag rulesets don't cover `V*`.

- **`nuget` environment protection** (repository admin, *Settings → Environments → nuget*):
  - *Deployment branches and tags*: "Selected branches and tags", allowing only the `main` branch and tags matching `v*`.
  - *Required reviewers* (optional, not configured): `main` already needs a code owner's approval and only admins can create `v*` tags. A reviewer here would also have to approve the prerelease of every merge to `main`.

  Trusted Publishing names this environment, so this restriction decides which refs can get a nuget.org API key. The `github.repository` check in the workflow only keeps forks out.
- **nuget.org Trusted Publishing** (no API key stored anywhere): on nuget.org, under *Trusted Publishing*, add a GitHub Actions policy:
  - Repository owner: `rarugitu`
  - Repository: `ef-micro`
  - Workflow file: `ci.yml`
  - Environment: `nuget` (required: if it is empty, a branch can drop `environment: nuget` from the workflow and bypass the restriction above)
- **Repository variable** `NUGET_USER`: the nuget.org account name (profile name, not email) that owns the policy. *Settings → Secrets and variables → Actions → Variables.*
- **Tag ruleset**: allow only maintainers to create, update or delete `v*` tags. Add `V*` too (MinVer accepts upper-case tags).
