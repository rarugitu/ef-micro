# EF Micro benchmarks

Benchmarks for the performance and footprint targets in [PRD §9](../docs/PRD.md#9-non-functional-requirements).
Results and their interpretation are in [docs/benchmarks.md](../docs/benchmarks.md).

| Project / script | Measures |
|---|---|
| `Rarugitu.EfMicro.Benchmarks` | BenchmarkDotNet, EF Micro vs Dapper (baseline) vs EF Core 10 (`AsNoTracking`) vs linq2db 6 on PostgreSQL: single row by key, 100-row list, DTO projection, collection Include, Count, insert 1 row, insert 1,000 rows, context instance creation. It also contains an in-memory plan-cache benchmark (`QueryStringBenchmarks`). |
| `Rarugitu.EfMicro.ColdStart` | Time to the first query in a fresh process, 100-entity model: EF Micro vs EF Core 10 without a compiled model, with raw Npgsql and Dapper as the floor. |
| `aot-size.sh` | NativeAOT publish of `samples/Rarugitu.EfMicro.AotSample` (its default PostgreSQL build): binary size, publish warnings, start-up time, and the IL size of core + provider. |

## Requirements

- .NET SDK 11.0.x with the .NET 10 runtime (the projects target `net10.0`).
- Docker, unless you pass a connection string. Each run starts one `postgres:15` container through Testcontainers and removes it at the end.
- For `aot-size.sh`: the NativeAOT prerequisites (`clang`, and `zlib1g-dev` on Linux).

## Database benchmarks

Run all commands from the repository root.

```bash
# Quick local check: ShortRun job (1 launch, 3 warm-up and 3 measured iterations). About 3 minutes plus the build.
dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.Benchmarks -- --quick

# Numbers to publish: BenchmarkDotNet's default job (about 1 minute per scenario here; roughly 10 minutes for everything).
dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.Benchmarks

# One scenario (any BenchmarkDotNet argument works; without --filter everything runs)
dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.Benchmarks -- --quick --filter '*ListBenchmarks*'

# List the benchmarks
dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.Benchmarks -- --list flat

# Only create and seed the schema, then check that every library returns the same data
dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.Benchmarks -- --verify-only

# Use an existing PostgreSQL database instead of a container (or set EFMICRO_BENCH_PG).
# The tables Products, InsertedProducts, Blogs and Posts in that database are DROPPED and recreated.
dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.Benchmarks -- --quick \
  --connection "Host=localhost;Database=efmicro_bench;Username=postgres;Password=..."

# Another container image (or set EFMICRO_BENCH_PG_IMAGE)
dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.Benchmarks -- --quick --image postgres:18
```

Before BenchmarkDotNet runs, the host process:

1. starts the database once (Testcontainers), or uses `--connection` / `EFMICRO_BENCH_PG`;
2. creates the schema and seeds 10,000 products, 2,000 blogs and 10,000 posts;
3. runs every scenario once per library and compares the results with Dapper's. Each line shows `OK`, `DIFFERENT RESULT` (the run stops, because that is a benchmark bug), or the exception a library throws. For example, EF Micro reports `NotImplementedException` for features that aren't built yet.

Each benchmark method then runs in its own BenchmarkDotNet child process. The child gets the connection string from the inherited environment (`EFMICRO_BENCH_PG`), so it never appears in the printed job settings. A scenario that throws shows `NA` in the summary.

Results go to `BenchmarkDotNet.Artifacts/results/` (GitHub markdown, CSV, HTML and brief JSON). That folder is git-ignored. The joined summary at the end of the console output has one group per scenario, and each group's `Ratio` column is relative to Dapper.

### What each library runs

Every library runs the same query shape against the same rows. You can inspect the SQL in `Infrastructure/PostgreSqlBenchmarkProvider.cs` (Dapper) and in the `Libraries/*Access.cs` files.

- **Dapper** (baseline): hand-written SQL. It opens a pooled connection per operation. Include is one `LEFT JOIN` with multi-mapping. InsertRange is one multi-row `INSERT ... VALUES (...), ... RETURNING "Id"` with 6,000 parameters.
- **EF Micro**: the dynamic LINQ path with a warm plan cache. EF Micro has no precompiled queries yet. The source generator is referenced, as it is in the package. Writes use `InsertAsync` / `InsertRangeAsync`.
- **EF Core 10**: `AsNoTracking()` queries, without a compiled model or compiled queries. Writes use `Add`/`AddRange` + `SaveChangesAsync` on a reused context, and the change tracker is cleared after each write.
- **linq2db 6**: fluent mapping, with one `DataConnection` per operation. Include is `LoadWith`, which runs as a separate query for the children. Insert is `InsertWithInt32IdentityAsync`. InsertRange is `BulkCopyAsync` with `BulkCopyType.MultipleRows`, which builds multi-row INSERTs with inlined literal values and does not read identities back.

### Adding SQL Server

Everything provider-specific sits behind `Infrastructure/BenchmarkProvider.cs`: connection setup for each library, the schema/seed script, and Dapper's SQL. To add SQL Server, write a `SqlServerBenchmarkProvider` subclass (T-SQL schema, `TOP`/`OFFSET`, `OUTPUT INSERTED.[Id]`, `UseSqlServer` for EF Micro and EF Core, `UseSqlServer` for linq2db). Then add a case in `BenchmarkProvider.Create` and a container start in `Shared/BenchmarkServer.cs`, and select it with `--provider sqlserver`. The benchmark classes don't change.

## Cold start

```bash
# 15 fresh processes per probe (default), interleaved, after one untimed warm-up round
dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.ColdStart

# More runs, a subset of probes, or an existing database (EFMICRO_BENCH_PG also works)
dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.ColdStart -- --runs 31 --probes efmicro,efcore
dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.ColdStart -- --connection "Host=...;Database=...;Username=...;Password=..."
```

The harness creates 100 tables (`Entity001`..`Entity100`; with `--connection`, these are dropped and recreated). Each child process configures its library, creates a context, and reads `Entity050` by key. The harness reports medians of:

- the process wall time (start to exit);
- the in-process time, split into phases. `load` is the model assembly plus its module initializer (for EF Micro, the source generator's registrations). The other phases are `options`, `context`, `model` (forced with `context.Model`) and the first `query`.

The model is generated by `Rarugitu.EfMicro.ColdStart/generate-models.py`: 100 entities, 7 scalar properties each, and 99 reference navigations. The generated code goes into two model assemblies, one per ORM, so EF Micro's generated module initializers never run in the EF Core, Dapper or Npgsql processes. To regenerate it:

```bash
python3 benchmarks/Rarugitu.EfMicro.ColdStart/generate-models.py
```

## NativeAOT size and start-up

```bash
benchmarks/aot-size.sh            # 10 start-up runs
benchmarks/aot-size.sh 31         # more runs
EFMICRO_PG_CONNECTION="Host=...;Username=...;Password=...;Database=..." benchmarks/aot-size.sh   # also run the database sections once
```

The script publishes the sample to `artifacts/aot-sample` (git-ignored) for the current RID, without modifying the sample. It reports the IL size of `Rarugitu.EfMicro.dll` + `Rarugitu.EfMicro.PostgreSql.dll` against the 1 MB target.
