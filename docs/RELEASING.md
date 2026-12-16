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

## What CI does

On every push and pull request, the `ci` job:
1. builds and tests (PostgreSQL, SQL Server, NativeAOT sample);
2. packs the three packages;
3. runs the **package smoke test** (`tests/PackageSmokeTest`): a fresh app references only `Rarugitu.EfMicro.PostgreSql` from the packed files, checks that the generator ran, publishes with NativeAOT (warnings are errors) and queries PostgreSQL;
4. uploads the packages as the `packages` artifact.

The `publish` job runs only after `ci` passes, and only for:
- **a push to `main`** (a merged PR): publishes the prerelease, e.g. `10.0.1-alpha.0.3`;
- **a `v*` tag** whose commit is on `main`: publishes that exact version. A tag on another branch, or a tag that isn't a valid version, fails the job.

Pull requests and other branches never publish.

## Making a release

1. Make sure the commit on `main` you want to release has a green `ci` run.
2. Tag it and push the tag:
   ```bash
   git fetch origin
   git tag -a v10.0.0 -m "EF Micro 10.0.0" origin/main
   git push origin v10.0.0
   ```
3. The tag's `ci` run builds, tests and publishes `10.0.0`. Packages show up on nuget.org after its validation and indexing, usually within minutes.

Tag a prerelease the same way (`v10.0.0-preview.1`).

## One-time setup

- **nuget.org Trusted Publishing** (no API key stored anywhere): on nuget.org, under *Trusted Publishing*, add a GitHub Actions policy:
  - Repository owner: `rarugitu`
  - Repository: `ef-micro`
  - Workflow file: `ci.yml`
  - Environment: `nuget`
- **Repository variable** `NUGET_USER`: the nuget.org account name (profile name, not email) that owns the policy. *Settings → Secrets and variables → Actions → Variables.*
- **Recommended:** a tag ruleset that allows only maintainers to create `v*` tags, and optionally required reviewers on the `nuget` environment.
