# EF Micro benchmark results

This page holds the measured results for the performance and footprint targets in [PRD §9](PRD.md#9-non-functional-requirements). The commands to reproduce them are in [benchmarks/README.md](../benchmarks/README.md).

> **Status: preliminary.** These numbers come from a local quick run (BenchmarkDotNet `ShortRun`) in an arm64 development sandbox, plus a default-job re-run of three scenarios. They were measured at commit `0f8fa1c`, before EF Micro had Include, working DTO projections or precompiled queries. Don't publish them as the 1.0 numbers. PRD §13 asks for reproducible runs on CI hardware.

## Environment

| | |
|---|---|
| Machine | Linux arm64 VM (Apple silicon host), 10 vCPUs, 7.9 GB RAM, Docker 29.10.2 |
| Database | PostgreSQL 15.20 (`postgres:15`) in Docker, started once per run by Testcontainers and reached through a published port on 127.0.0.1 |
| Runtime | .NET 10.0.16 (Arm64 RyuJIT), SDK 11.0.101, `Release`, JIT (not ReadyToRun), runtime default GC settings |
| Tools | BenchmarkDotNet 0.15.8 |
| Libraries | EF Micro `0f8fa1c` (with its source generator), Dapper 2.1.100, EF Core 10.0.16 + Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4, linq2db 6.6.0, Npgsql 11.0.0 (all libraries) |

## Method

- **Data:** 10,000 `Products` (7 columns), 2,000 `Blogs`, 10,000 `Posts` (5 per blog), and an empty `InsertedProducts` table for writes. The data is seeded once per run, and the whole database fits in PostgreSQL's buffer cache.
- **Verification:** before measuring, the host runs every scenario once per library and compares each result with Dapper's (`--verify-only` runs only this step). All libraries return identical data, apart from the EF Micro gaps listed below.
- **Same SQL shape:**
  - Dapper runs hand-written SQL that matches what the ORMs generate (checked with `ToQueryString()` and linq2db's `LastQuery`).
  - Every operation is one unit of work that rents a pooled connection and returns it.
  - The ORMs use their dynamic LINQ path with a warm cache. There are no compiled queries, and EF Core runs without a compiled model.
  - EF Core queries use `AsNoTracking()`.
  - Details per library are in the README.
- **Baseline:** Dapper (`Ratio` = mean / Dapper's mean; `Alloc` = allocated bytes per operation).
- **Jobs:**
  - `--quick` uses `ShortRun`: 1 launch, 3 warm-up and 3 measured iterations.
  - The default job uses BenchmarkDotNet's automatic iteration count (at least 15 iterations).
  - Every benchmark method runs in its own process.
- **Cold start:** a separate harness starts 15 fresh processes per library, interleaved, after one untimed round, and reports medians. BenchmarkDotNet can't measure a cold process.

## PRD targets vs. results

| PRD §9 metric | Target | Result | Verdict |
|---|---|---|---|
| Precompiled query, warm: 1 row by key, 100-row list | Mean ≤ Dapper + 5%, allocations ≤ Dapper | EF Micro has no precompiled queries yet (design note in ARCHITECTURE.md §8). For reference, the dynamic path measures 1.07× / 2.28× alloc (by key) and 1.07× / 1.63× alloc (list) with the default job. | **NOT-YET-IMPLEMENTED** |
| Dynamically composed query, warm plan cache: by key | ≤ EF Core 10 `NoTracking`, time and allocations | Default job: 115.2 µs / 7.58 KB vs EF Core 123.0 µs / 9.68 KB | **PASS** |
| Dynamic query: 100-row list | same | Default job: time ties (291.6 ± 2.0 µs vs 292.3 ± 1.6 µs), but allocations are 9% over EF Core (56.59 KB vs 51.75 KB). | **FAIL** (allocations) |
| Dynamic query: Count with filter | same | Default job: 636.8 ± 4.7 µs vs 631.2 ± 12.5 µs, a tie within the error. Allocations are 7.92 KB vs 8.59 KB. | **PASS** (allocations); time is a tie |
| Dynamic query: DTO projection | same | EF Micro throws `InvalidOperationException` ("rewriting a node of type NewExpression must return a non-null value…") for `Select(p => new ProductDto { … })`. An anonymous-type `Select` throws `NotImplementedException` (QRY-2). | **NOT-YET-IMPLEMENTED** |
| Dynamic query: Include collection | same | `NotImplementedException: Include/ThenInclude not implemented yet (REL-3)` | **NOT-YET-IMPLEMENTED** |
| Cold start (context + first query, 100-entity model) | ≥ 5× faster than EF Core 10 without a compiled model | 3.45× (in-process 137.5 ms vs 474.2 ms); 3.24× by process wall time | **FAIL** |
| `InsertAsync` (1 row) | ≤ Dapper + 10% | 1.01× (117.2 µs vs 116.2 µs), 1.14× alloc | **PASS** |
| `InsertRangeAsync` (1,000 rows) | ≤ EF Core 10 `AddRange` + `SaveChanges` | 15.0 ms / 2.4 MB vs EF Core 20.8 ms / 9.5 MB (0.72×) | **PASS** |
| Context instance creation | No model work; allocation-light | 24.0 ns, 192 B (EF Core: 570.5 ns, 1,056 B) | **PASS** |
| Package size (core + one provider) | < 1 MB of IL | 373.0 KiB (`Rarugitu.EfMicro.dll` 353.5 KiB + `Rarugitu.EfMicro.PostgreSql.dll` 19.5 KiB) | **PASS** |
| NativeAOT (§9 AOT, §13) | Reference app publishes with zero warnings | AOT sample: 0 warnings, 13.3 MiB native binary (linux-arm64), every implemented section passes against PostgreSQL | **PASS** (for implemented features) |

## Results per scenario (quick run, `ShortRun`)

Times are BenchmarkDotNet means. With 3 iterations, differences under about 5% are within noise; see [Caveats](#caveats). All four libraries used the same container in one run.

### Query: single row by key

`FirstOrDefaultAsync(p => p.Id == id)`, with `id` cycling through 1..10,000.

| Library | Mean | Ratio | Allocated | Alloc ratio |
|---|---:|---:|---:|---:|
| Dapper | 106.7 µs | 1.00 | 3,408 B | 1.00 |
| **EF Micro** | 113.3 µs | 1.06 | 7,920 B | 2.32 |
| EF Core 10 | 121.4 µs | 1.14 | 10,032 B | 2.94 |
| linq2db 6 | 121.0 µs | 1.13 | 19,568 B | 5.74 |

### Query: 100-row list (filter + order)

`Where(p => p.Category == category && p.Price >= minPrice).OrderBy(p => p.Id).Take(100)`

| Library | Mean | Ratio | Allocated | Alloc ratio |
|---|---:|---:|---:|---:|
| Dapper | 268.2 µs | 1.00 | 35,568 B | 1.00 |
| **EF Micro** | 307.4 µs | 1.15 | 58,129 B | 1.63 |
| EF Core 10 | 291.9 µs | 1.09 | 52,835 B | 1.49 |
| linq2db 6 | 329.6 µs | 1.23 | 70,408 B | 1.98 |

### Query: projection to DTO (100 rows)

The same filter, then `Select(p => new ProductDto { Id = p.Id, Name = p.Name, Price = p.Price })`.

| Library | Mean | Ratio | Allocated | Alloc ratio |
|---|---:|---:|---:|---:|
| Dapper | 249.1 µs | 1.00 | 20,928 B | 1.00 |
| **EF Micro** | NA: `InvalidOperationException` in translation | | | |
| EF Core 10 | 304.3 µs | 1.22 | 48,707 B | 2.33 |
| linq2db 6 | 305.0 µs | 1.22 | 60,632 B | 2.90 |

### Query: Include collection (20 blogs × 5 posts)

`Where(b => b.Id <= 20).OrderBy(b => b.Id).Include(b => b.Posts)`. Dapper runs EF Core's single-query SQL (one `LEFT JOIN`) with multi-mapping. linq2db's `LoadWith` runs a second query for the posts.

| Library | Mean | Ratio | Allocated | Alloc ratio |
|---|---:|---:|---:|---:|
| Dapper | 196.5 µs | 1.00 | 93,830 B | 1.00 |
| **EF Micro** | NA: `NotImplementedException` (REL-3) | | | |
| EF Core 10 | 331.0 µs | 1.68 | 128,436 B | 1.37 |
| linq2db 6 | 387.2 µs | 1.97 | 88,191 B | 0.94 |

### Query: Count with filter

`CountAsync(p => p.IsActive && p.Price >= minPrice)` scans about 6,400 matching rows on the server, so the server dominates.

| Library | Mean | Median | Ratio | Allocated | Alloc ratio |
|---|---:|---:|---:|---:|---:|
| Dapper | 672.7 µs | 660.9 µs | 1.00 | 2,920 B | 1.00 |
| **EF Micro** | 1,018.1 µs | 704.6 µs | 1.52 | 8,104 B | 2.78 |
| EF Core 10 | 680.3 µs | 681.6 µs | 1.01 | 8,816 B | 3.02 |
| linq2db 6 | 637.6 µs | 637.2 µs | 0.95 | 7,792 B | 2.67 |

EF Micro's mean comes from one outlier iteration out of three: its median is within 7% of Dapper's. This scenario is re-run with the default job below.

### Insert: 1 row

Each library reads the generated identity back: Dapper with `RETURNING "Id"`, EF Micro with `InsertAsync`, EF Core with `Add` + `SaveChangesAsync`, linq2db with `InsertWithInt32IdentityAsync`.

| Library | Mean | Ratio | Allocated | Alloc ratio |
|---|---:|---:|---:|---:|
| Dapper | 116.2 µs | 1.00 | 4,952 B | 1.00 |
| **EF Micro** | 117.2 µs | 1.01 | 5,624 B | 1.14 |
| EF Core 10 | 128.9 µs | 1.11 | 16,208 B | 3.27 |
| linq2db 6 | 124.5 µs | 1.07 | 18,416 B | 3.72 |

### Insert: 1,000 rows

All four create the 1,000 entities inside the measured call. Each iteration is 16 operations, and the table is truncated between iterations.

- **Dapper:** one multi-row `INSERT … VALUES … RETURNING "Id"` with 6,000 parameters.
- **EF Micro:** `InsertRangeAsync`, which sends batched single-row INSERTs in an implicit transaction and reads the ids back.
- **EF Core:** `AddRange` + `SaveChangesAsync`, which also batches and reads the ids back.
- **linq2db:** `BulkCopyAsync(MultipleRows)`. It builds multi-row INSERTs with the values inlined as literals and doesn't read the ids back, so it isn't the same work.

| Library | Mean | Ratio | Allocated | Alloc ratio |
|---|---:|---:|---:|---:|
| Dapper | 8.16 ms | 1.00 | 3.86 MB | 1.00 |
| **EF Micro** | 15.02 ms | 1.87 | 2.40 MB | 0.62 |
| EF Core 10 | 20.76 ms | 2.58 | 9.50 MB | 2.46 |
| linq2db 6 | 7.27 ms | 0.90 | 1.00 MB | 0.26 |

### Context instance creation

Create and dispose, with no database round trip and the models already built. Dapper's row is `NpgsqlDataSource.CreateConnection()` + `Dispose()` (its unit of work); linq2db's is `new DataConnection(options)`. EF Core runs without context pooling.

| Library | Mean | Ratio | Allocated | Alloc ratio |
|---|---:|---:|---:|---:|
| Dapper (connection object) | 36.4 ns | 1.00 | 176 B | 1.00 |
| **EF Micro** | 24.0 ns | 0.66 | 192 B | 1.09 |
| EF Core 10 | 570.5 ns | 15.67 | 1,056 B | 6.00 |
| linq2db 6 | 15.9 ns | 0.44 | 264 B | 1.50 |

### EF Micro plan-cache hit, no database

`QueryStringBenchmarks.CachedQueryToString`: parameter extraction, a plan-cache hit and `ToQueryString()` for `Where(i => i.Id > id).OrderBy(i => i.Name).Take(10)`. It took **3.88 µs and 8,936 B**. That's an upper bound on EF Micro's per-query front-end cost, because it includes formatting the SQL string with parameter declarations.

### Default-job re-run

BenchmarkDotNet's default job, run on the same day and in the same environment, for the three warm-query scenarios that have a dynamic-query verdict (`--filter '*SingleByKeyBenchmarks*' '*ListBenchmarks*' '*CountBenchmarks*'`). Each row shows the mean ± the 99.9% error half-width.

| Scenario | Dapper | **EF Micro** | EF Core 10 | linq2db 6 |
|---|---:|---:|---:|---:|
| Single row by key: mean | 108.0 ± 1.0 µs | **115.2 ± 1.5 µs (1.07)** | 123.0 ± 0.8 µs (1.14) | 125.1 ± 1.2 µs (1.16) |
| Single row by key: allocated | 3.33 KB | **7.58 KB (2.28)** | 9.68 KB (2.91) | 19.11 KB (5.74) |
| 100-row list: mean | 271.4 ± 1.4 µs | **291.6 ± 2.0 µs (1.07)** | 292.3 ± 1.6 µs (1.08) | 300.7 ± 1.2 µs (1.11) |
| 100-row list: allocated | 34.73 KB | **56.59 KB (1.63)** | 51.75 KB (1.49) | 68.49 KB (1.97) |
| Count with filter: mean | 633.1 ± 9.3 µs | **636.8 ± 4.7 µs (1.01)** | 631.2 ± 12.5 µs (1.00) | 610.3 ± 4.8 µs (0.96) |
| Count with filter: allocated | 2.85 KB | **7.92 KB (2.78)** | 8.59 KB (3.01) | 7.61 KB (2.67) |

What changes from the quick run:

- **100-row list:** EF Micro's time ties EF Core's. In the quick run it was 5% slower, which was noise. Allocations are still 9% above EF Core's (56.59 vs 51.75 KB), so the scenario still fails the "≤ EF Core NoTracking" target.
- **Count:** the quick run's 1.52× was one outlier. With the default job, all three ORMs are within each other's error bars: EF Micro +0.9% vs EF Core, and EF Core's error is ±2%. Allocations pass.
- **Single row by key:** EF Micro passes on both time and allocations, as in the quick run.

## Cold start

`benchmarks/Rarugitu.EfMicro.ColdStart`, 15 runs per probe, medians in ms [min–max]. The model has 100 entities, 7 scalar properties each, and 99 reference navigations. Each probe creates its options and context, then reads `Entity050` by key.

| Probe | Process wall time | In-process total | Phases (median, ms) |
|---|---:|---:|---|
| Npgsql (floor) | 85.9 [84.7–87.2] | 71.7 [70.1–72.5] | query 71.7 |
| Dapper | 104.6 [102.7–114.1] | 91.2 [89.2–100.3] | query 91.2 |
| **EF Micro** | 150.8 [147.8–153.0] | 137.5 [134.5–139.6] | load 32.6, options 0.6, context 1.8, model 19.1, query 82.9 |
| EF Core 10 (no compiled model) | 489.2 [483.6–494.5] | 474.2 [469.0–479.5] | load 1.9, options 8.7, context 47.2, model 247.1, query 169.2 |

EF Core / EF Micro: **3.45×** in-process and 3.24× by process wall time, against a target of ≥ 5×. Both ORMs pay Npgsql's own first-use cost, measured as the floor at 71.7 ms. Without the floor, EF Micro adds 65.8 ms and EF Core adds 402.5 ms (6.1×). The PRD target is stated on the totals, so it is reported as FAIL.

What the phases mean:

- `load` covers loading the model assembly and running its module initializers. For EF Micro, that is the source generator's registrations (see Hotspots).
- `model` forces `context.Model`.
- `query` is the first query, including Npgsql's first connection.

## NativeAOT and footprint

Measured with `benchmarks/aot-size.sh`, which publishes `samples/Rarugitu.EfMicro.AotSample` for linux-arm64 without modifying it.

| | |
|---|---|
| IL: `Rarugitu.EfMicro.dll` | 353.5 KiB |
| IL: `Rarugitu.EfMicro.PostgreSql.dll` | 19.5 KiB |
| IL: core + PostgreSQL provider | **373.0 KiB** (target < 1 MB: PASS) |
| IL: `Rarugitu.EfMicro.SqlServer.dll` | 31.0 KiB |
| `Rarugitu.EfMicro.Generator.dll` (build time only) | 100.5 KiB |
| NativeAOT binary (sample + EF Micro + Npgsql + runtime) | 13.3 MiB (13,586 KiB), 0 publish warnings |
| AOT start-up, no database (model, expression-tree and SQL sections) | median 3.6 ms over 10 runs |
| AOT sample against PostgreSQL (all implemented sections, schema included) | passes, about 21 ms per run |

The binary size has no PRD target. It includes Npgsql and the .NET runtime. This run did not split out how much of it comes from EF Micro.

## Hotspots in EF Micro

These come from the measured deltas plus reading the code, not from a profiler trace. Treat the attributions as leads.

- **Per row: about 180 B/row over Dapper.** In the list scenario, after subtracting the one-row query, EF Micro allocates about 507 B/row, Dapper about 325 B/row and EF Core about 432 B/row. `Query/Execution/EntityMaterializer.Materialize` contributes in four ways:
  - It allocates an `object?[]` per row.
  - It reads every column through `TypeMapping.ReadValue` → `ReadProviderValue` → `DbDataReader.GetValue`. That boxes each value-type column (int, decimal, bool, DateTime) and uses Npgsql's untyped read path.
  - `TypePlan.Create` allocates `complexValues` (`new object?[0]` when the type has no complex properties) on every row.
  - Per property per row, `TypePlan.Create` runs `IsBound(binding, property.Name)` with string compares and sets values through `PropertyAccessor.SetValue(object, object?)` (unboxing).

  A typed shaper would remove these costs. It would use `GetFieldValue<T>` and the generated `GeneratedPropertyAccessor<TEntity, TProperty>` setters, and it would be compiled or generated once per plan, as ARCHITECTURE.md §6 step 4 describes. This is the main reason the list scenario fails the "≤ EF Core" allocation target.
- **Per query: about 4.5 KB over Dapper** in the single-row-by-key scenario. Every execution does the following:
  - `QueryPipeline.Prepare` allocates a parameter `Dictionary<string, object?>`.
  - `ParameterExtractor.Extract` runs a `Nominator` (a `HashSet<Expression>`), rebuilds the parameterized expression tree, and reads captured values by reflection (`FieldInfo.GetValue` in `TryEvaluateFast`).
  - `QueryPlanCache.GetOrAdd` hashes and compares the whole tree structurally (`ExpressionEqualityComparer`).
  - `QueryExecutor.ExecuteSingleAsync` wraps `EnumerateAsync`, so `FirstOrDefaultAsync` goes through two async state machines and an `IAsyncEnumerator`.

  Precompiled queries would remove the front-end work; that design is in ARCHITECTURE.md §8.
- **Cold start: generated registrations cost more than the model build.** The `load` phase takes 32.6 ms, against 19.1 ms for `model`. It runs 101 generated `[ModuleInitializer] Register()` methods (`Rarugitu.EfMicro.Generated.EntityInfo_*`), which create about 900 `GeneratedPropertyAccessor<TEntity, TProperty>` generic instantiations and their delegates at assembly load. Possible fixes:
  - Register lazily: one initializer that registers per-type factories, so each entity's work happens the first time the model needs it.
  - Use fewer generic instantiations.
  - Ship ReadyToRun images.

  Even removing this phase entirely would only bring the in-process ratio to about 4.5×. The rest of the gap is in the first query: 82.9 ms against Npgsql's 71.7 ms for the whole floor process.
- **Null semantics in SQL.** For `p.Category == category`, where both the column and the captured parameter are nullable, EF Micro renders `("Category" = @c OR ("Category" IS NULL AND @c IS NULL))`. EF Core 10 renders `"Category" = @category`, because it caches SQL per parameter-nullability combination. PostgreSQL plans the unprepared statement with the actual value, so this made no measurable difference here. It is a risk for prepared or cached plans (SQL Server), though, and was not measured.
- **`InsertRangeAsync` vs a multi-row INSERT.** EF Micro is 1.87× Dapper's single multi-row statement, but it meets the PRD target (≤ EF Core). Sending multi-row `VALUES` batches with `RETURNING` would close most of the gap with Dapper, but needs care with ordering guarantees.

## Caveats

- **Sandbox hardware.** An arm64 VM on a laptop-class host with 10 vCPUs shared with Docker. Absolute times are not representative of servers, and the x64 JIT may rank differently.
- **Docker networking.** PostgreSQL is reached through Docker's published port on loopback, so a round trip costs about 100 µs and dominates the single-row scenarios. ORM overhead differences of a few µs are close to the noise there; allocation numbers are not affected.
- **ShortRun noise.** With 3 iterations, one outlier moves the mean, as in EF Micro's Count. Verdicts that depend on a few percent of time use the default-job re-run. The others should be confirmed with the default job on dedicated hardware before they are published.
- **Single provider.** Only PostgreSQL ran. SQL Server can't run on arm64, but the benchmark is structured for it (`BenchmarkProvider`).
- **EF Core provider version.** `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4 was built against Npgsql 10.x but ran here on Npgsql 11.0.0, because the repository pins Npgsql 11.0.0 centrally. It passed the verification step. No `VersionOverride` was needed.
- **Fairness choices that favour the competitors:**
  - EF Core writes reuse one context and clear its change tracker, instead of creating a context per write.
  - linq2db's BulkCopy doesn't read ids back.
  - Dapper's InsertRange is a single statement.

  No EF Micro-specific tuning was applied.
- **JIT only.** No ReadyToRun or NativeAOT for the database benchmarks or the cold start. The AOT numbers above come from the sample.
