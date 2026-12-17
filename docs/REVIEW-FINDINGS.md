# EF Micro review: summary of findings

Review of commit `b863a0d` (`10.0.0-alpha`), 2026-12-16/17. This is the summary for people. The work list for fixing, with repros and acceptance criteria per item, is [REVIEW-FIX-TASKS.md](REVIEW-FIX-TASKS.md); the IDs below point into it.

## Verdict

Not ready for a stable `10.0.0`. The design holds up and most of the surface works, but there are 20 issues that return wrong data, lose data, leak across tenants or break builds, plus many places where the docs promise more than the code does.

## How it was reviewed

- Release build, about 30 probe programs against PostgreSQL 15, and four parallel sub-reviews (queries, writes/transactions, model/mapping, generator/packaging). The main findings of each sub-review were re-run independently.
- **SQL Server could not be run** in the review sandbox. SQL Server findings come from generated SQL, parameter inspection and an offline T-SQL parser. Items marked *(not run on SQL Server)* need confirmation on a real server.
- Benchmarks were not re-run.

## 1. Must fix

### Queries that silently return wrong results

| ID | Problem | Evidence |
|---|---|---|
| Q-1 | Join or `SelectMany` after `Take`, `Skip`, `Distinct` or `GroupBy`: the outer query is not wrapped in a subquery | `Take(2).Join(...)` returned 2 rows instead of 5 |
| Q-2 | Client code in the final `Select` sees empty collections | `Include(c => c.Orders).Select(c => new { N = CountOrders(c) })` gives `N = 0` |
| Q-3 | NULLs in `Distinct`/`GroupBy`/`Union` columns: dropped in child collections, exception at root | `[1,2]` instead of `[null,1,2]` |
| Q-4 | Parentheses dropped for right operands | `a * (b / c)` emitted as `a * b / c` |
| Q-5 | C# `^` emitted as `^` on PostgreSQL (exponentiation) | wrong rows |
| Q-6 | `GetValueOrDefault()` on `enum?`/`DateOnly?` becomes `COALESCE(col, NULL)` | NULL rows never match |
| Q-7 | `Min`/`Max`/`OrderBy` on string-stored enums compare names | PRD says rejected |

### Data isolation, mapping and security

| ID | Problem | Evidence |
|---|---|---|
| S-1 | Tenant filter reads the first context instance when the context is not captured as `this` | tenant 2 read, updated and bulk-deleted tenant 1's rows |
| S-2 | Every `IEntityTypeConfiguration<T>` in the assembly is applied to every context mapping `T`; silently not applied for generic contexts and contexts with a private nested entity set | `ShopDb` got `ArchiveOrderConfiguration`'s filter |
| S-3 | `HasColumnType` / `[Column(TypeName)]` only rename the type | SQL Server `decimal(19,4)` sent as `decimal(18,2)` *(not run on SQL Server)*; PostgreSQL `jsonb`, `citext`, `timestamp` broken |
| S-4 | Two navigations silently share one FK property | `Payer` is always the customer |
| S-5 | Literals are inlined into SQL text | injection with `standard_conforming_strings=off`; values in logs and traces |
| S-6 | PostgreSQL inline `TimeSpan` of 24 h or more renders a wrong literal | 0 rows; 1 with a variable |

### Writes and transactions

| ID | Problem | Evidence |
|---|---|---|
| W-1 | `InsertRangeAsync` not atomic in a `TransactionScope` with `Enlist=false` | 42 of 60 rows committed |
| W-2 | PostgreSQL: failed single-row write poisons the user transaction, `CommitAsync()` returns normally | nothing saved, nothing thrown |
| W-3 | SQL Server: rows-affected `-1` (`SET NOCOUNT ON`) treated as success; trigger rows inflate the count | *(code reading; not run on SQL Server)* |
| W-4 | Disposing a context during an operation inside its transaction hangs | session left `idle in transaction` |
| W-5 | `ExecuteDeleteAsync`/`ExecuteUpdateAsync` over a join with a subquery source emit invalid SQL | 42601 |
| W-6 | In a `TransactionScope`, an overlapping operation gets a second connection | false `MicroConcurrencyException` |

### Build, AOT and release

| ID | Problem | Evidence |
|---|---|---|
| G-1 | Generator breaks valid builds: `file`-scoped types, `[Obsolete(error: true)]` or `[Experimental]` members | CS0400, CS0619 |
| G-2 | NativeAOT: collection projections of value types outside nine hard-coded ones throw at run time | "missing native code" *(AOT run by sub-review)* |
| G-3 | NativeAOT: private nested entity gives IL2036 at publish | *(AOT run by sub-review)* |
| R-1 | `nuget` environment has no branch restriction or reviewers | any branch push can publish |

## 2. Should fix

**Model and mapping** (M-1 … M-12)
- `byte` (PostgreSQL), `sbyte`, `ushort`, `char` cannot be compared in queries.
- `Include` fails for `IEnumerable<T>`/`IReadOnlyList<T>` initialised with `[]`, a null `Collection<T>?`, read-only wrappers, arrays.
- A computed get-only property makes the model invalid.
- `private set` on a base class fails when the base is generic or in another assembly.
- Class-level `[NotMapped]` ignored; namespaces starting with `System` lose navigations; a recursive `[ComplexType]` runs out of memory; self-references need explicit configuration.
- `bool` ↔ string converter reads unknown text as `false`.
- `int Id` is always identity: explicit values replaced; bare 23502 without identity.
- Members of an optional struct complex type are not queryable.

**Queries** (Q-8 … Q-14)
- Required navigation to a filtered entity becomes a LEFT JOIN.
- Expressions that translate but fail or differ in the database (filtered `Include` with a navigation, `bool? & bool?`, date arithmetic, `Max(bool)`, `string + enum`, `bool.ToString()`, `Trim()`, `Distinct().Count()`, `GroupBy(constant)`, `(int)decimal` on PostgreSQL).
- SQL Server `OPENJSON` lists lose `TimeOnly` seconds and format `DateOnly` by locale *(SQL text only)*.
- Not translated: `string.Compare`, `char` overloads, date differences, `.ToArray()` in projections.

**Writes and API** (W-7 … W-13, A-1 … A-5)
- Set-based writes: raw provider exceptions, `TagWith` dropped, version counters not advanced, keyless deletes allowed.
- Interceptor fires only for entity writes.
- Non-generic `MicroContextOptions` registered first-wins.
- Plan cache stops at 10,000 shapes with no eviction or log.
- PostgreSQL package depends on Npgsql 11 (pulls `Microsoft.Extensions.*` 11.x).

**Generator and analyzers** (G-4 … G-8)
- `Configure` runs twice unless applied as a literal `ApplyConfiguration(new X())`.
- `AsSingleQuery()` does not silence the runtime warning.
- Analyzer false positives (EFM1001/1003/1004/1008) and an unsatisfiable EFM1007 *(sub-review, not re-run)*.

## 3. Docs versus implementation

| Doc | Says | Actually |
|---|---|---|
| `docs/PRD.md:211`, `:219` | `IgnoreQueryFilters("SoftDelete")`, `BeginTransactionAsync(ct)` | Neither compiles |
| `docs/PRD.md:130`, `:172` | Walkthrough model with `[Timestamp] byte[]` on `UseNpgsql` | Invalid on PostgreSQL (needs `uint`) |
| PRD FLT-3 | Filter values per context instance | Only when the lambda captures `this` |
| PRD Security, `docs/ARCHITECTURE.md:192` | Values are always parameters | Literals are inlined |
| `docs/PRD.md:436` | Ordering on string enums rejected | `Min`/`Max`/`OrderBy` run |
| PRD REL-1, REL-2 | Explicit FK per relationship; INNER JOIN when required | Shared FK accepted; LEFT JOIN when target has a filter |
| PRD WRT-2, `docs/ARCHITECTURE.md:135` | Range insert atomic; failed write keeps the transaction usable | W-1, W-2 |
| PRD MAP-2, MAP-6, MAP-8, MAP-9 | `[NotMapped]`; generated accessors; keyless writes throw; `char`/small ints | Class-level ignored; base-class gaps; `ExecuteDeleteAsync` works; comparisons fail |
| PRD DIA-4, interceptor XML docs | A command interceptor | Entity writes only |
| PRD QRY-12 | `TagWith` adds a comment | Dropped on set-based writes |
| `docs/ARCHITECTURE.md:178` | `ILIKE`, `NpgsqlBatch` | Neither exists in `src` |
| `docs/ARCHITECTURE.md:185`, `PartialUpdateSelector.cs:8` | Tuple selector `e => (e.A, e.B)` | C# rejects it (CS8143) |
| `docs/ARCHITECTURE.md:217`, `:233` | Include creates the declared collection shape | Helper has no callers |
| ARCHITECTURE §2 | `Microsoft.Extensions` 10.0.x, not 11.x | Npgsql 11 brings 11.x |
| ARCHITECTURE §7 | Provider errors wrapped in `MicroUpdateException` | Not for set-based writes |
| `docs/diagnostics.md:64`, `:3`, `:84` | `AsSingleQuery()` silences the warning; warnings mean the build would fail; config classes applied once | It does not; false positives; applied twice / to other contexts |
| `README.md:72`, `docs/PRD.md:41`, `:407` | No runtime reflection; generated materializers and parameter writers | Reflection fallback exists; those are not generated |
| `README.md:78`, `:85` | No AOT warnings; SQL Server AOT tested | IL2036 case; CI runs the AOT sample on PostgreSQL only |
| PRD QRY-4, FLT-6, `docs/PRD.md:419`, `SqlServerTranslators.cs:10` | Per-provider function list, filter docs, migration guide, `docs/providers.md` | None exist |
| `docs/RELEASING.md:50` | Other branches never publish | Only the workflow `if:` prevents it |
| `docs/benchmarks.md:51` | 507.0 + 39.5 KiB | 513.0 + 40.5 KiB |
| PRD §11 | List of differences from EF Core | Missing: identity values ignored, client-side `DateTime.Now`, UTC-only PostgreSQL `DateTime`, config-class auto-apply, no savepoint per write |

## 4. Behind the scenes (working as designed, but worth knowing)

- **Model:** built once per context type from the first instance; no model-cache-key hook.
- **Configuration classes:** applied automatically before `OnModelCreating`.
- **Clock:** `DateTime.Now`/`UtcNow` are evaluated on the application server per execution.
- **PostgreSQL dates:** `DateTime` is always `timestamptz` and must be UTC.
- **Lists:** `Contains` becomes a padded `IN` list on SQL Server (`OPENJSON` above about 2,000 values) and an array on PostgreSQL.
- **Logging:** query log line, span and duration are emitted after enumeration ends and include consumer time; the multiple-collection warning is logged on every execution; `MicroConcurrencyException` messages include key values.
- **Connections:** outside a transaction each operation leases its own pooled connection; nested operations inside `await foreach` use extra connections.
- **Split queries:** several statements, no transaction, not a consistent snapshot.
- **Filters:** `IgnoreQueryFilters()` anywhere, even in a subquery, disables filters for the whole query; a captured `IQueryable` from another context runs with the executing context's filter values.
- **Writes:** columns generated on insert are never written by `UpdateAsync`; `InsertRangeAsync` batches 42 rows per command.
- **Materialization:** a fast path catches any exception and re-reads the row, so constructors and setters can run twice *(code reading)*; NULL in a non-nullable `string` is silently null.
- **Dynamic queries:** non-generic `IQueryProvider` methods throw.
- **Cross-assembly entities:** private members use reflection accessors.

## 5. Checked and fine

- 48,000 mixed queries on 32 threads: no wrong results or parameter mix-ups.
- 95 of 100 query shapes produce T-SQL that parses cleanly; the rest are clean translation errors.
- LIKE escaping, identifier quoting, `TagWith` sanitisation, null semantics, paging SQL, shape-cache correctness.
- Per-execution evaluation of `this.TenantId` and ambient static values.
- Parameter masking in logs; provider error text hidden without sensitive logging.
- Transaction and savepoint API, cancellation, pool return.
- PostgreSQL round trips for the mapped types; converters; complex types; keys.
- Generator determinism, package layout, SourceLink, MinVer rules.
