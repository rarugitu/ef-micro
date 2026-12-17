# EF Micro benchmark results

This page holds the measured results for the performance and footprint targets in [PRD §9](PRD.md#9-non-functional-requirements). The commands to reproduce them are in [benchmarks/README.md](../benchmarks/README.md).

> **Status: current as of commit `bc6e657` (2026-12-17), except the cold start, measured again at `fb121dd` after the [cold-start work](#cold-start-work-fb121dd).** Every benchmark, the cold start and `aot-size.sh` ran again after the fixes for the review of `b863a0d` (see [REVIEW-FIX-STATUS.md](REVIEW-FIX-STATUS.md)), with BenchmarkDotNet's default job for every scenario: see [Release re-run](#release-re-run-bc6e657). The [PRD targets](#prd-targets-vs-results) table uses these numbers. The sections after the re-run are earlier measurements (the performance pass at `40429f9` / `perf-pass`, and commit `0f8fa1c`), kept for comparison; they don't describe the current code.
>
> These are still local runs in an arm64 development sandbox. Don't publish them as the 1.0 numbers: PRD §13 asks for reproducible runs on CI hardware.

## Environment

| | |
|---|---|
| Machine | Linux arm64 VM (Apple silicon host), 10 vCPUs, 7.9 GB RAM, Docker 29.10.2 |
| Database | PostgreSQL 15 (`postgres:15`) in Docker, started once per run by Testcontainers and reached through a published port on 127.0.0.1 |
| Runtime | .NET 10.0.16 (Arm64 RyuJIT), SDK 11.0.101, `Release`, JIT (not ReadyToRun), runtime default GC settings |
| Tools | BenchmarkDotNet 0.15.8 |
| Libraries | EF Micro with its source generator: `bc6e657` (release re-run); `40429f9` (before) and `perf-pass` (after) in the performance pass. Dapper 2.1.100, EF Core 10.0.16 + Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4, linq2db 6.6.0. Npgsql 10.0.4 for every library in the release re-run; 11.0.0 in the earlier runs. |

## Method

- **Data:** 10,000 `Products` (7 columns), 2,000 `Blogs`, 10,000 `Posts` (5 per blog), and an empty `InsertedProducts` table for writes. The data is seeded once per run, and the whole database fits in PostgreSQL's buffer cache.
- **Verification:** before measuring, the host runs every scenario once per library and compares each result with Dapper's (`--verify-only` runs only this step). All libraries return identical data, before and after the pass (linq2db's bulk insert doesn't read ids back).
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
- **Release re-run:** `dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.Benchmarks` (default job, every scenario), then the cold-start harness with `--runs 15`, then `benchmarks/aot-size.sh 31` with `EFMICRO_PG_CONNECTION` set, one after the other. In the full run, the 1,000-row insert, the list, the count and Dapper's projection were disturbed: errors of up to 30% of the mean, and Dapper's unchanged code up to 1.6× slower than in any earlier run. Those four scenarios were run again right away with the same job (`--filter '*InsertRangeBenchmarks*' '*ListBenchmarks*' '*CountBenchmarks*' '*ProjectionBenchmarks*'`), and their numbers come from that second run, where every error is under 2% of the mean.
- **Before/after (performance pass):** the before and after runs used the same commands (`--quick --filter '*ListBenchmarks*' '*CountBenchmarks*' '*IncludeBenchmarks*' '*ProjectionBenchmarks*' '*SingleByKeyBenchmarks*' '*QueryStringBenchmarks*'`, then the cold-start harness with `--runs 15`), one after the other. The other libraries' code is identical in both runs, so their rows show the run-to-run noise.

## PRD targets vs. results

Results are from the [release re-run](#release-re-run-bc6e657) at `bc6e657`, BenchmarkDotNet's default job. The value in brackets is the last measurement before the review fixes.

| PRD §9 metric | Target | Result | Verdict |
|---|---|---|---|
| Precompiled query, warm: 1 row by key, 100-row list | Mean ≤ Dapper + 5%, allocations ≤ Dapper | EF Micro has no precompiled queries yet (design note in ARCHITECTURE.md §8). For reference, the dynamic path measures 1.06× time / 1.28× allocations (by key) and 1.02× / 0.76× (list). | **NOT-YET-IMPLEMENTED** |
| Dynamically composed query, warm plan cache: by key | ≤ EF Core 10 `NoTracking`, time and allocations | 116.9 µs / 4.47 KB vs EF Core 124.6 µs / 9.77 KB (before: 113.7 µs / 4.21 KB) | **PASS** |
| Dynamic query: 100-row list | same | 277.9 µs / 26.49 KB vs EF Core 293.7 µs / 51.68 KB (before: 278.5 µs / 26.38 KB) | **PASS** |
| Dynamic query: Count with filter | same | 628.4 µs / 4.47 KB vs EF Core 643.4 µs / 8.70 KB (before: 625.9 µs / 4.36 KB) | **PASS** |
| Dynamic query: DTO projection | same | 272.5 µs / 21.35 KB vs EF Core 280.7 µs / 48.00 KB (before: 268.8 µs / 21.20 KB) | **PASS** |
| Dynamic query: Include collection | same | 222.3 µs / 105.89 KB vs EF Core 294.5 µs / 125.37 KB (before, quick run: 223.0 µs / 105.31 KB) | **PASS** |
| Cold start (context + first query, 100-entity model) | No ratio target (≥ 5× was dropped as unreachable); measured and reported | 4.23× at `fb121dd` (in-process 114.2 ms vs 483.1 ms); 3.91× by process wall time. With EF Micro compiled ReadyToRun (an experiment, not shipped): 5.28×. Earlier: 3.81× at `bc6e657`, 3.89× at `c90c3e2`, 3.97× after the performance pass, 3.32× before it. | Reported |
| `InsertAsync` (1 row) | ≤ Dapper + 10% | 0.99× (117.2 µs vs 118.1 µs), 1.17× alloc (at `0f8fa1c`: 1.01×, 1.14× alloc) | **PASS** |
| `InsertRangeAsync` (1,000 rows) | ≤ EF Core 10 `AddRange` + `SaveChanges` | 14.6 ms / 2.42 MB vs EF Core 19.4 ms / 9.50 MB, 0.75× (at `0f8fa1c`: 0.72×) | **PASS** |
| Context instance creation | No model work; allocation-light | 31.4 ns, 224 B (EF Core: 612.1 ns, 1,056 B) (at `0f8fa1c`: 24.0 ns, 192 B) | **PASS** |
| Package size (core + one provider) | < 1 MB of IL | 750.5 KiB (`Rarugitu.EfMicro.dll` 696.5 KiB + `Rarugitu.EfMicro.PostgreSql.dll` 54.0 KiB); at `b863a0d`: 553.5 KiB; at `fb121dd`: 754.0 KiB (699.0 + 55.0 KiB) | **PASS** |
| NativeAOT (§9 AOT, §13) | Reference app publishes with zero warnings | AOT sample: 0 warnings, 16.9 MiB native binary (linux-arm64), every section passes against PostgreSQL (and against SQL Server in CI) | **PASS** |

## Cold-start work (`fb121dd`)

Measured on 2026-12-17 on the `cold-start` branch at `fb121dd`, with the same harness and command (`--runs 15`) and in the same environment as the [release re-run](#release-re-run-bc6e657), whose cold start (`bc6e657`) is the "before". The other benchmarks weren't run again. After start-up, the only change on their paths is that a context instance no longer allocates when it first looks up its context type's services: 104 B less per instance.

| Probe | Process wall time | In-process | Phases (median, ms) |
|---|---:|---:|---|
| Npgsql (floor) | 84.9 [83.1–88.4] | 70.4 [68.9–73.9] | query 70.4 |
| Dapper | 104.4 [101.7–114.1] | 90.7 [88.4–101.0] | query 90.7 |
| **EF Micro** | **127.7 [125.2–132.8]** | **114.2 [112.1–118.0]** | load 3.8, options 0.8, context 1.8, model 21.3, query 86.3 |
| EF Core 10 (no compiled model) | 499.3 [490.0–518.1] | 483.1 [474.6–503.0] | load 1.9, options 8.6, context 47.0, model 252.4, query 172.3 |

EF Core / EF Micro: **4.23×** in-process and 3.91× by process wall time (before: 3.81× and 3.56×, EF Micro 125.6 ms), EF Micro's phases moved from load 8.5, model 25.9, query 88.3 ms to load 3.8, model 21.3, query 86.3 ms.

Each change was measured on its own with a probe that times the same phases in a fresh process, alternating the builds before and after the change over 25 runs, and with the runtime's JIT events:

1. **Register generated entity information from one module initializer.** One generated method registers every entity type with its member list as a string and factories for its accessors and constructors. The accessors are created on first use. Load: 9.1 → 4.5 ms.
2. **Skip attribute reflection where generated code knows there is none.** The generator marks the entity types and members whose declarations, all in the project it compiles, carry no attributes, and the model build doesn't look for attributes on those. Model: 25.8 → 24.0 ms.
3. **Build the first model with less JIT-compiled code.** A collection keyed by a value type is JIT-compiled for that type, and one keyed by a reference type uses the framework's precompiled code, so the start-up caches are keyed by reference types. PostgreSQL type mappings and query-filter checks are created on first use. Model: 24.3 → 21.4 ms, with 71 fewer methods compiled.
4. **Start using the query shape cache when a query runs again.** A shape can only hit for a query whose plan is cached, so the first queries don't analyze their shapes (ARCHITECTURE.md §6). First query's translation: 19.5 → 17.5 ms, with 45 fewer methods compiled.
5. **Find a context's services without allocating.** No cold-start effect.

Where the time goes now: EF Micro adds 43.8 ms to the Npgsql floor, and Dapper adds 20.3 ms. In the probe, building the model takes about 21 ms, of which 12 ms is JIT compilation (381 methods), and translating the first query takes about 18 ms, of which 15 ms is JIT compilation (498 methods). The rest of the first query is Npgsql's own start-up, which every library pays. No single EF Micro method costs more than about 1 ms to compile. The largest are the generated registration and the context's set initialization for the 100-entity model, about 2 ms together, which grows with the number of entity types. `ModelFinalizer`'s steps cost 0.25–0.5 ms each. Code changes are unlikely to remove much more: 5× would need about 96.6 ms, within about 6 ms of Dapper.

**ReadyToRun (experiment, not shipped).** The same harness right after, with only `Rarugitu.EfMicro.dll` and `Rarugitu.EfMicro.PostgreSql.dll` compiled ahead of time (crossgen2 10.0.16, linux-arm64, `-O`). Everything else, including the application's generated code, Npgsql and EF Core, is still JIT-compiled:

| Probe | Process wall time | In-process | Phases (median, ms) |
|---|---:|---:|---|
| Npgsql (floor) | 84.2 [83.2–86.1] | 70.2 [69.5–72.3] | query 70.2 |
| Dapper | 103.8 [102.3–106.8] | 90.7 [89.5–93.2] | query 90.7 |
| **EF Micro, ReadyToRun** | **103.6 [102.2–107.6]** | **91.0 [89.4–94.9]** | load 3.5, options 0.4, context 1.6, model 11.4, query 73.9 |
| EF Core 10 (no compiled model) | 495.7 [488.8–521.2] | 480.5 [474.0–506.6] | load 1.7, options 8.4, context 46.4, model 251.2, query 170.7 |

EF Core / EF Micro: **5.28×** in-process and 4.78× by process wall time, as fast as Dapper. The images are 1,939.5 KiB and 138.5 KiB, against 699.0 KiB and 55.0 KiB of IL. They contain code for one operating system and architecture: on any other the runtime ignores that code and JIT-compiles the IL. An application published with `PublishReadyToRun` gets the same effect for its dependencies today. The package doesn't ship such images (one set per runtime identifier would make it about 12 MB).

**Conclusion.** The PRD's original target, ≥ 5×, isn't reachable by a JIT-compiled library on top of Npgsql: Npgsql's own start-up is 70 ms of the 96.6 ms that 5× allows. The PRD now has no ratio target for the cold start. The realistic figure is **about 4.2×** faster than EF Core 10 without a compiled model, **about 5.3×** when EF Micro is compiled ReadyToRun, and a few milliseconds of start-up under NativeAOT.

## Release re-run (`bc6e657`)

Measured on 2026-12-17 at commit `bc6e657` (the squash merge of the review fixes), in the environment above, with Npgsql 10.0.4 for every library. How it ran is under [Method](#method) ("Release re-run").

### Database benchmarks (default job)

Mean (ratio to Dapper) and allocated bytes per operation (ratio to Dapper). Every error (99.9% confidence half-interval) is under 3.5% of the mean.

| Scenario | Dapper | **EF Micro** | EF Core 10 | linq2db 6 |
|---|---:|---:|---:|---:|
| Single row by key | 110.2 µs, 3.49 KB | **116.9 µs (1.06), 4.47 KB (1.28)** | 124.6 µs (1.13), 9.77 KB (2.80) | 123.6 µs (1.12), 19.39 KB (5.55) |
| 100-row list | 272.4 µs, 34.90 KB | **277.9 µs (1.02), 26.49 KB (0.76)** | 293.7 µs (1.08), 51.68 KB (1.48) | 301.4 µs (1.11), 68.80 KB (1.97) |
| Projection to DTO (100 rows) | 250.5 µs, 20.60 KB | **272.5 µs (1.09), 21.35 KB (1.04)** | 280.7 µs (1.12), 48.00 KB (2.33) | 288.2 µs (1.15), 59.27 KB (2.88) |
| Include collection (20 × 5) | 194.0 µs, 91.80 KB | **222.3 µs (1.15), 105.89 KB (1.15)** | 294.5 µs (1.52), 125.37 KB (1.37) | 379.7 µs (1.96), 86.42 KB (0.94) |
| Count with filter | 634.0 µs, 3.02 KB | **628.4 µs (0.99), 4.47 KB (1.48)** | 643.4 µs (1.01), 8.70 KB (2.88) | 601.7 µs (0.95), 7.77 KB (2.58) |
| Insert: 1 row | 118.1 µs, 5,129 B | **117.2 µs (0.99), 5,992 B (1.17)** | 127.4 µs (1.08), 16,312 B (3.18) | 131.8 µs (1.12), 18,601 B (3.63) |
| Insert: 1,000 rows | 6.07 ms, 3.86 MB | **14.64 ms (2.41), 2.42 MB (0.63)** | 19.42 ms (3.20), 9.50 MB (2.46) | 3.71 ms (0.61), 0.98 MB (0.25) |
| Context instance creation | 46.7 ns, 184 B | **31.4 ns (0.68), 224 B (1.22)** | 612.1 ns (13.21), 1,056 B (5.74) | 19.0 ns (0.41), 264 B (1.43) |
| Plan-cache hit + `ToQueryString()`, no database | | **2.49 µs, 4.70 KB** | | |

The list, count, projection and 1,000-row insert rows come from the second run (see Method). Compared with the last measurements before the review fixes:

- **Time:** every warm query is within 3% of its earlier default-job mean, so within the run-to-run noise; the plan-cache hit got faster (3.89 µs → 2.49 µs, quick run before).
- **Allocations:** slightly higher per query: by key 4.21 → 4.47 KB, count 4.36 → 4.47 KB, list 26.38 → 26.49 KB, context creation 192 → 224 B. The review fixes added per-execution work (for example constants sent as parameters and row-count checks), which may explain it; this was not profiled.
- **Writes:** unchanged within the noise, despite the savepoint and row-count checks the fixes added: `InsertRangeAsync` 15.0 → 14.6 ms (0.72× → 0.75× of EF Core), the 1-row insert 1.01× → 0.99× of Dapper.

### Cold start

`benchmarks/Rarugitu.EfMicro.ColdStart`, 15 runs per probe, medians in ms [min–max].

| Probe | Process wall time | In-process | Phases (median, ms) |
|---|---:|---:|---|
| Npgsql (floor) | 85.3 [83.9–87.6] | 70.6 [69.6–73.6] | query 70.6 |
| Dapper | 104.3 [101.9–105.1] | 90.9 [88.7–91.5] | query 90.9 |
| **EF Micro** | **138.9 [137.4–141.1]** | **125.6 [123.6–127.7]** | load 8.5, options 0.8, context 1.8, model 25.9, query 88.3 |
| EF Core 10 (no compiled model) | 493.9 [489.9–503.6] | 479.0 [474.7–488.2] | load 1.8, options 8.7, context 46.7, model 250.5, query 170.2 |

EF Core / EF Micro: **3.81×** in-process and 3.56× by process wall time, against the original target of ≥ 5× (since dropped). This agrees with the measurement at `c90c3e2` (3.89×, 122.4 ms, below) within the noise; the phases are the same. See [After the review fixes](#after-the-review-fixes) for where the time went then, and [Cold-start work](#cold-start-work-fb121dd) for the measurement after the changes that followed (4.23×).

### NativeAOT and footprint

`benchmarks/aot-size.sh 31`, linux-arm64.

| | |
|---|---|
| IL: `Rarugitu.EfMicro.dll` | 696.5 KiB (at `b863a0d`: 513.0 KiB) |
| IL: `Rarugitu.EfMicro.PostgreSql.dll` | 54.0 KiB (at `b863a0d`: 40.5 KiB) |
| IL: core + PostgreSQL provider | **750.5 KiB** (at `b863a0d`: 553.5 KiB; target < 1 MB: PASS) |
| IL: `Rarugitu.EfMicro.SqlServer.dll` | 61.0 KiB (after the pass: 43.0 KiB) |
| `Rarugitu.EfMicro.Generator.dll` (build time only) | 149.0 KiB (after the pass: 101.5 KiB) |
| NativeAOT binary (sample + EF Micro + Npgsql + runtime) | 16.9 MiB (17,294 KiB; after the pass: 14.0 MiB), 0 publish warnings |
| AOT start-up, no database (model, expression-tree and SQL sections) | median 5.3 ms over 31 runs (min 5.0, max 10.3); after the pass: 3.8 ms over 5 runs |
| AOT sample against PostgreSQL (all sections, schema included) | passes, 112 ms in one run |

The core + PostgreSQL IL grew by 197 KiB (36%) since `b863a0d`, all of it from the review fixes; 273.5 KiB of headroom is left under the 1 MB target. The sample gained sections during the review fixes, so its start-up and database times aren't directly comparable with the earlier ones.

## Performance pass: before and after

What changed (branch `perf-pass`, one commit per step):

1. **Typed materialization** (`Materialize entities with typed column setters`). Entities are set through typed column setters built on the generated accessors (`GetInt32`, `GetString`, `GetFieldValue<T>`, enums through their underlying type), with no per-row `object?[]` and no boxing. Only nullable columns call `IsDBNull`. Projections read scalars with typed getters. A query whose root is a single entity without includes skips the identity map. Value converters, complex types, constructor binding, identity resolution and Include keep the previous path; when a typed read fails (for example a NULL in a non-nullable column), the row is re-read with the previous code, so errors are unchanged.
2. **Per-query overhead** (`Skip parameter extraction for warm query shapes`). A shape cache in front of the plan cache recognizes a query expression without rebuilding or hashing the parameterized tree, and evaluates the captured values with the extractor's own rules. Parameter values live in an array with shared names instead of a dictionary per execution. `Queryable` operator methods are looked up once per element type, single-result queries without collections run in one async state machine instead of an iterator inside another, and prefixed parameter names are built once per statement.
3. **Cold start** (`Create generated accessors on first use`). Generated registrations carry only member metadata and a factory for the typed accessors, and constructor factories are named methods instead of lambdas. Start-up no longer JIT-compiles and instantiates the accessors and closure classes of every entity type.

### Warm queries (quick run, `ShortRun`)

Mean (ratio to Dapper) and allocated bytes per operation (ratio to Dapper). With 3 iterations, time differences under about 5% are noise: compare the Dapper, EF Core and linq2db rows, whose code did not change.

| Scenario | Library | Before | After |
|---|---|---:|---:|
| Single row by key | Dapper | 110.5 µs, 3.33 KB | 109.2 µs, 3.33 KB |
| | **EF Micro** | 115.8 µs (1.05), 8.34 KB (2.51) | **112.4 µs (1.03), 4.21 KB (1.27)** |
| | EF Core 10 | 125.9 µs (1.14), 9.68 KB (2.91) | 123.9 µs (1.13), 9.68 KB (2.91) |
| | linq2db 6 | 123.8 µs (1.12), 19.11 KB (5.74) | 124.5 µs (1.14), 19.58 KB (5.88) |
| 100-row list | Dapper | 268.2 µs, 34.73 KB | 269.6 µs, 34.73 KB |
| | **EF Micro** | 310.9 µs (1.16), 64.50 KB (1.86) | **279.2 µs (1.04), 26.23 KB (0.76)** |
| | EF Core 10 | 289.4 µs (1.08), 51.60 KB (1.49) | 310.5 µs (1.15), 51.71 KB (1.49) |
| | linq2db 6 | 308.5 µs (1.15), 68.49 KB (1.97) | 311.5 µs (1.16), 68.61 KB (1.98) |
| Projection to DTO (100 rows) | Dapper | 249.9 µs, 20.44 KB | 252.5 µs, 20.44 KB |
| | **EF Micro** | 275.7 µs (1.10), 34.04 KB (1.67) | **271.6 µs (1.08), 21.55 KB (1.05)** |
| | EF Core 10 | 326.1 µs (1.30), 47.53 KB (2.33) | 279.9 µs (1.11), 47.60 KB (2.33) |
| | linq2db 6 | 305.1 µs (1.22), 59.10 KB (2.89) | 311.0 µs (1.23), 59.21 KB (2.90) |
| Include collection (20 × 5) | Dapper | 199.2 µs, 91.63 KB | 196.0 µs, 91.63 KB |
| | **EF Micro** | 262.5 µs (1.32), 121.91 KB (1.33) | **223.0 µs (1.14), 105.31 KB (1.15)** |
| | EF Core 10 | 330.7 µs (1.66), 125.40 KB (1.37) | 307.2 µs (1.57), 125.28 KB (1.37) |
| | linq2db 6 | 391.0 µs (1.96), 86.12 KB (0.94) | 392.0 µs (2.00), 86.12 KB (0.94) |
| Count with filter | Dapper | 611.1 µs, 2.85 KB | 636.6 µs, 2.85 KB |
| | **EF Micro** | 621.8 µs (1.02), 8.23 KB (2.89) | **639.5 µs (1.00), 4.21 KB (1.48)** |
| | EF Core 10 | 640.6 µs (1.05), 8.61 KB (3.02) | 643.4 µs (1.01), 8.61 KB (3.02) |
| | linq2db 6 | 632.9 µs (1.04), 7.61 KB (2.67) | 635.2 µs (1.00), 7.61 KB (2.67) |
| Plan-cache hit + `ToQueryString()`, no database | **EF Micro** | 4.03 µs, 8.69 KB | **3.89 µs, 4.62 KB** |

Per row (list minus by-key, over 100 rows), EF Micro now allocates about 225 B, against about 575 B before; Dapper allocates about 320 B and EF Core about 430 B. Per query, EF Micro's allocations over Dapper in the by-key scenario went from 5.01 KB to 0.88 KB.

### Default-job re-run (after)

BenchmarkDotNet's default job, run right after the quick runs, for the warm-query scenarios with a dynamic-query verdict (`--filter '*SingleByKeyBenchmarks*' '*ListBenchmarks*' '*CountBenchmarks*' '*ProjectionBenchmarks*'`). Each cell is the mean (ratio to Dapper) and the allocated bytes; every standard error is under 0.3% of its mean.

| Scenario | Dapper | **EF Micro** | EF Core 10 | linq2db 6 |
|---|---:|---:|---:|---:|
| Single row by key | 108.3 µs, 3.33 KB | **113.7 µs (1.05), 4.21 KB** | 123.0 µs (1.14), 9.68 KB | 123.2 µs (1.14), 19.05 KB |
| 100-row list | 268.4 µs, 34.73 KB | **278.5 µs (1.04), 26.38 KB** | 290.9 µs (1.08), 51.60 KB | 299.5 µs (1.12), 68.49 KB |
| Projection to DTO | 252.7 µs, 20.44 KB | **268.8 µs (1.06), 21.20 KB** | 280.6 µs (1.11), 47.71 KB | 286.9 µs (1.14), 59.34 KB |
| Count with filter | 613.7 µs, 2.85 KB | **625.9 µs (1.02), 4.36 KB** | 639.9 µs (1.04), 8.61 KB | 609.8 µs (0.99), 7.76 KB |

The quick run had EF Core's list at 310.5 µs; with the default job it is 290.9 µs, still above EF Micro's 278.5 µs.

### Cold start

`benchmarks/Rarugitu.EfMicro.ColdStart`, 15 runs per probe, medians in ms [min–max]. The model has 100 entities, 7 scalar properties each, and 99 reference navigations. Each probe creates its options and context, then reads `Entity050` by key. Before and after ran back to back.

| Probe | Process wall time, before | Process wall time, after | In-process, before | In-process, after | Phases after (median, ms) |
|---|---:|---:|---:|---:|---|
| Npgsql (floor) | 86.7 [85.6–89.8] | 87.1 [86.0–89.9] | 72.7 [71.2–75.5] | 72.7 [71.7–75.2] | query 72.7 |
| Dapper | 105.3 [103.3–110.5] | 106.6 [104.3–110.5] | 92.1 [90.9–97.2] | 92.9 [91.1–96.8] | query 92.9 |
| **EF Micro** | 157.4 [155.7–162.2] | **134.4 [132.0–138.1]** | 144.1 [142.6–149.0] | **121.0 [118.6–124.2]** | load 8.5 (before 32.4), options 0.8, context 1.8, model 19.6 (19.4), query 90.6 (89.6) |
| EF Core 10 (no compiled model) | 492.4 [489.0–505.2] | 494.8 [490.0–511.9] | 478.0 [474.5–490.5] | 479.8 [475.0–495.9] | load 1.8, options 8.7, context 47.7, model 250.5, query 171.5 |

EF Core / EF Micro: **3.97×** in-process (before: 3.32×) and 3.68× by process wall time (before: 3.13×), against the original target of ≥ 5× (since dropped). Reaching 5× would mean an in-process total of about 96 ms: 23 ms above the Npgsql floor, about what Dapper adds (20 ms).

What the phases mean:

- `load` covers loading EF Micro and the model assembly and running its module initializers (the source generator's registrations). It went from 32.4 ms to 8.5 ms.
- `model` forces `context.Model`.
- `query` is the first query, including Npgsql's first connection.

Where the remaining time goes, measured with `System.Runtime.JitInfo` and the JIT's method list in an instrumented copy of the harness (not committed):

- **The first query is mostly JIT.** It JIT-compiles about 2,600 methods; the Npgsql floor process compiles about 1,900. EF Micro's own query pipeline (translation, SQL generation, plan compilation, execution) accounts for most of the difference, about 18 ms. A second query of a new shape on another entity type, with the code already compiled, takes 1.9 ms; repeating the first query takes 1.1 ms.
- **The model build is half JIT, half first-use reflection.** About 370 methods are compiled (11 ms of JIT). Building the same model again in the same process takes 3.5 ms.
- Precompiled queries (PRD §10) would skip translation and its JIT for precompiled call sites; ReadyToRun images of EF Micro would remove most of the rest. Neither was done in this pass: the first is not implemented, and the second would give EF Micro a packaging advantage the other libraries don't get in this benchmark.

#### After the review fixes

Measured on 2026-12-17 at commit `c90c3e2`, with the same harness and command (`--runs 15`), in the same kind of arm64 development sandbox, against `postgres:15` in a local container. One run, not back to back with the numbers above.

| Probe | Process wall time | In-process | Phases (median, ms) |
|---|---:|---:|---|
| Npgsql (floor) | 85.0 [81.7–95.2] | 70.4 [67.9–78.2] | query 70.4 |
| Dapper | 102.0 [99.4–108.5] | 88.7 [86.4–94.0] | query 88.7 |
| **EF Micro** | **136.2 [133.5–237.5]** | **122.4 [120.7–213.1]** | load 8.3, options 0.8, context 1.8, model 25.4, query 86.6 |
| EF Core 10 (no compiled model) | 490.7 [475.6–627.7] | 475.6 [460.5–601.9] | load 1.8, options 8.4, context 45.9, model 247.8, query 169.4 |

EF Core / EF Micro: **3.89×** in-process and 3.60× by process wall time, against the original target of ≥ 5× (since dropped). The total barely moved from the pass (121.0 ms). The model phase grew from 19.6 ms to 25.4 ms, possibly from the validation checks the review fixes added (facets, lengths, filters, collection shapes), while the first query got slightly faster (90.6 → 86.6 ms); the phases were not profiled again, so the cause is not confirmed. 5× needs an in-process total of about 95 ms, 25 ms above the Npgsql floor, where EF Micro now adds 52 ms and Dapper 18 ms. The remaining levers are the ones above: generating the finished model at build time instead of building and validating it at start-up, a cheaper first execution of the result shaper than `Expression.Compile` (interpretation), and precompiled queries.

## NativeAOT and footprint after the performance pass

Measured with `benchmarks/aot-size.sh` after the pass, which publishes `samples/Rarugitu.EfMicro.AotSample` for linux-arm64 without modifying it. The review of `b863a0d` measured the IL sizes again (513.0 KiB + 40.5 KiB); the other rows were not re-measured then. For the current numbers, see the [release re-run](#nativeaot-and-footprint).

| | |
|---|---|
| IL: `Rarugitu.EfMicro.dll` | 507.0 KiB (before the pass: 475.0 KiB; at `b863a0d`: 513.0 KiB) |
| IL: `Rarugitu.EfMicro.PostgreSql.dll` | 39.5 KiB (at `b863a0d`: 40.5 KiB) |
| IL: core + PostgreSQL provider | **546.5 KiB** (at `b863a0d`: 553.5 KiB; target < 1 MB: PASS) |
| IL: `Rarugitu.EfMicro.SqlServer.dll` | 43.0 KiB |
| `Rarugitu.EfMicro.Generator.dll` (build time only) | 101.5 KiB |
| NativeAOT binary (sample + EF Micro + Npgsql + runtime) | 14.0 MiB (14,369 KiB), 0 publish warnings |
| AOT start-up, no database (model, expression-tree and SQL sections) | median 3.8 ms over 5 runs |
| AOT sample against PostgreSQL (all sections, schema included) | passes, about 27 ms per run |

The binary size has no PRD target. It includes Npgsql and the .NET runtime.

## Older results (commit `0f8fa1c`)

The performance pass did not change the write path or context creation, so these were not measured again then. The [release re-run](#release-re-run-bc6e657) has the current numbers.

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

## Hotspots in EF Micro after the pass

These come from allocation sampling (`GCAllocationTick` events), JIT method lists and reading the code. Treat the attributions as leads.

- **Per query: about 0.9 KB over Dapper** in the single-row-by-key scenario (4.21 KB vs 3.33 KB). Building the LINQ expression tree at the call site is part of it, and EF Core and linq2db pay it too. The rest is EF Micro's per-execution state: the parameter values array, the shaper context, the connection lease and the boxed parameter value. Precompiled queries (ARCHITECTURE.md §8) would remove the expression tree and the shape lookup.
- **Per row: about 225 B in the list scenario,** against about 320 B for Dapper and 430 B for EF Core. That is mostly the entity and its strings. Entities with value converters, optional complex types or a constructor that binds them still use the boxed path.
- **Cold start: the JIT.** See [Cold start](#cold-start-1) under the performance pass.
- **Null semantics in SQL.** For `p.Category == category`, where both the column and the captured parameter are nullable, EF Micro renders `("Category" = @c OR ("Category" IS NULL AND @c IS NULL))`. EF Core 10 renders `"Category" = @category`, because it caches SQL per parameter-nullability combination. PostgreSQL plans the unprepared statement with the actual value, so this made no measurable difference here. It is a risk for prepared or cached plans (SQL Server), though, and was not measured.
- **`InsertRangeAsync` vs a multi-row INSERT.** EF Micro is 1.87× Dapper's single multi-row statement, but it meets the PRD target (≤ EF Core). Sending multi-row `VALUES` batches with `RETURNING` would close most of the gap with Dapper, but needs care with ordering guarantees.

## Caveats

- **Sandbox hardware.** An arm64 VM on a laptop-class host with 10 vCPUs shared with Docker. Absolute times are not representative of servers, and the x64 JIT may rank differently.
- **Docker networking.** PostgreSQL is reached through Docker's published port on loopback, so a round trip costs about 100 µs and dominates the single-row scenarios. ORM overhead differences of a few µs are close to the noise there; allocation numbers are not affected.
- **ShortRun noise.** With 3 iterations, one outlier moves the mean: Dapper's Count moved by 4% and EF Core's list by 7% between the before and after runs with unchanged code. Verdicts that depend on time use the default-job re-run. The others should be confirmed with the default job on dedicated hardware before they are published.
- **Shared sandbox.** Other workloads (including other PostgreSQL containers) ran on the same VM during the measurements. Before and after ran back to back to limit the effect, and the unchanged libraries' rows show how much it moved the numbers.
- **Single provider.** Only PostgreSQL ran. SQL Server can't run in the arm64 sandbox (the image is amd64-only), and there is no SQL Server benchmark provider yet, but the benchmark is structured for it (`BenchmarkProvider`).
- **EF Core provider version.** In the earlier runs, `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4, built against Npgsql 10.x, ran on Npgsql 11.0.0, because the repository pinned Npgsql 11.0.0 centrally then. It passed the verification step. No `VersionOverride` was needed. The release re-run used Npgsql 10.0.4, which the repository now pins for every library, so all of them ran on the driver EF Core 10 was built for.
- **Fairness choices that favour the competitors:**
  - EF Core writes reuse one context and clear its change tracker, instead of creating a context per write.
  - linq2db's BulkCopy doesn't read ids back.
  - Dapper's InsertRange is a single statement.

  No EF Micro-specific tuning was applied.
- **JIT only.** No ReadyToRun or NativeAOT for the database benchmarks or the cold start. The AOT numbers above come from the sample.
