# Fix notes: infra (A-2, A-5)

Doc changes the docs agent must make, the behavior decisions taken, and differences from EF Core for PRD §11.

## A-2 Query caches evict instead of stopping at 10,000

- **Behavior:** each context type (strictly: each context type + provider + naming convention, one `ContextServices`)
  has three caches: query plans, query shapes (the front of the plan cache that skips parameter extraction) and
  `ExecuteUpdate`/`ExecuteDelete` plans. Each holds at most 10,000 entries (`PlanCache.MaxEntries`, not configurable).
  Beyond that the least recently used entries are evicted with a second-chance ("clock") scheme: a hit only sets a bit
  on the entry (no lock, no reordering); adding to a full cache takes a lock and replaces the first entry not used
  since the clock hand last passed it. New entries start unused, so a stream of one-off queries replaces other one-off
  queries before the queries in regular use. Evicted queries are compiled again the next time they run. Before: past
  10,000 entries nothing new was cached and every new shape was compiled on every execution, silently.
- **Warning:** event `20520` `Rarugitu.EfMicro.Query.QueryCacheFullWarning` (category `Rarugitu.EfMicro.Query`, level
  Warning), logged when a cache first has to evict, once per cache and logger factory (same pattern as the REL-5
  warning). Text: "The query plan cache of 'App.ShopDb' reached its limit of 10000 entries: from now on the least
  recently used entries are evicted and compiled again when they are used. This usually means that queries put changing
  values into the expression tree, for example with Expression.Constant(value) in dynamically built queries, instead
  of capturing them in variables, which become parameters." (cache names: "query plan", "query shape",
  "ExecuteUpdate/ExecuteDelete plan").
- **Metrics** (meter `Rarugitu.EfMicro`, names in `MicroDiagnosticNames`):
  - `rarugitu.efmicro.query.cache.entries` (`QueryCacheEntries`): observable up-down counter, unit `{entry}`, the
    current number of entries of each cache.
  - `rarugitu.efmicro.query.cache.misses` (`QueryCacheMisses`): counter, unit `{miss}`. A `query_plan` or `write_plan`
    miss compiles a plan; a `query_shape` miss runs parameter extraction (and then looks up the plan cache).
  - Tags on both: `rarugitu.efmicro.query.cache.kind` (`query_plan`, `query_shape`, `write_plan`),
    `rarugitu.efmicro.context` (full name of the context type), `db.system.name`.
- **TagWith is no longer part of the cache key:** the `TagWith` text is extracted like a value (never sent as a SQL
  parameter) and the plan renders the `-- tag` comment lines in front of the statement per execution. The SQL text is
  unchanged (same comment lines, same sanitizing, same parameter names), but queries that differ only in their tags
  (request ids, user names in tags, ...) now share one plan and one shape. Same for `ExecuteUpdate`/`ExecuteDelete`.
- **Docs to update:**
  - ARCHITECTURE.md §6 (pipeline / plan cache, QRY-10): the caches are bounded at 10,000 entries per context type with
    clock (second-chance LRU) eviction; hits are lock-free; `TagWith` text is not part of the key and is rendered per
    execution.
  - PRD QRY-10 and the diagnostics documentation (`docs/diagnostics.md` or the DIA section): the warning event 20520 and
    the two metrics above, with their tags; advice to capture values in variables instead of building
    `Expression.Constant` nodes, because constants are part of the query shape.
  - PRD QRY-12 (TagWith): dynamic tag texts do not create new plans.
- **Differences from EF Core (PRD §11):** EF Core keeps compiled queries in a size-limited `MemoryCache` and evicts as
  well, but its `TagWith` argument is `[NotParameterized]`, so every distinct tag text is a separate cache entry; in EF
  Micro tags never create entries. EF Core has no equivalent of the "cache full" warning.

## A-5 Diagnostics timing and content

### 1. Query timing (fixed)

- **Behavior:** a query's span starts right before its command executes (before: it was created after the reader
  closed, with a back-dated start time), so an in-flight streamed query is visible. The span ends when the reader is
  closed and has an event `received-first-response` (same name as Npgsql's) when the reader opened.
- The "Executed DbCommand" log line (event 20101) of a query and `db.client.operation.duration` now use the execution
  time: command start until the reader opened, like EF Core. Before, both included the time the caller spent between
  rows. The log line is still written when the reader is closed (it keeps
  the row count, DIA-1) and gains the total time in a second field: `Executed DbCommand (12ms, 30 rows read in 1215ms)
  [Parameters=[...], ...]`, structured fields `Elapsed`, `Rows`, `TotalElapsed`, `Parameters`, `CommandType`,
  `CommandTimeout`, `CommandText`. Write commands keep `Executed DbCommand (12ms, 1 rows)` (no reader).
- Synchronous enumeration no longer leaves EF Micro's or the provider's span as `Activity.Current` while the caller
  processes rows: the caller's activity is current again once the reader is open and after it is closed.
- Unchanged (record in docs): the interceptor's executed hook still runs when the reader is closed with
  `Duration` = total time (A-3's documented contract); an error thrown while reading rows (not while executing) is not
  recorded as a failed command (log, span and interceptor see a completed command with the rows read so far).
- **Docs:** diagnostics documentation / PRD DIA-1, DIA-2: the two durations, when the log line is written, the span's
  extent and event; `db.client.operation.duration` is execution time for queries.

### 2. Span nesting and `db.collection.name` (fixed)

- **Behavior:** EF Micro's span is current while the command executes for every command, so Npgsql's span (and the span
  OpenTelemetry's SqlClient instrumentation creates) is its child for queries (all paths: streaming, `ToList`, scalar
  and single results, each split-query statement) as it already was for entity writes. `ExecuteUpdateAsync` and
  `ExecuteDeleteAsync` were already fixed by A-3 (they run in a `CommandScope`); a regression test now covers them.
- Query spans (and their metrics) carry `db.collection.name` and are named `SELECT <table>` when the statement reads a
  single table (no joins or set operations; a subquery over a single table counts). Otherwise they stay `SELECT`
  without `db.collection.name`. The existing test `WriteDiagnosticsTests.Commands_create_client_spans_following_OpenTelemetry_conventions`
  was updated: the `CountAsync` span is now `SELECT Products`.
- The interceptor's `MicroCommandEventData.TableName` stays `null` for queries (A-3's contract).

### 3. `error.type` on SQL Server (fixed)

- **Behavior:** `error.type` (spans and the error metrics) is the database's error code: the SQLSTATE on PostgreSQL (as
  before) and the error number on SQL Server (`SqlException.Number` as a string, e.g. `2627`, `208`) instead of
  `Microsoft.Data.SqlClient.SqlException`. The same code is also recorded as `db.response.status_code`. Other
  exceptions keep the exception type's full name. New provider SPI member `DatabaseProvider.GetErrorCode(DbException)`
  (default: `SqlState`; SQL Server overrides it).
- **CI only:** `SqlServerInfraDiagnosticsTests` (error code `208`, SqlClient command events under EF Micro's span).

### 4. Non-generic `IQueryProvider.CreateQuery`/`Execute` (kept, message improved)

- **Behavior:** still `NotSupportedException` (runtime generic instantiation is not NativeAOT-safe). The messages now
  name the generic alternatives (`IQueryProvider.CreateQuery<TElement>(Expression)`, `Execute<TResult>(Expression)`,
  the generic `System.Linq.Queryable` operators) and say that libraries building queries with non-generic calls
  (dynamic LINQ libraries) are not supported.
- **Docs / migration guide:** list it under "not supported", with the generic alternatives.

### 5. Queryables of another context instance (fixed: rejected)

- **Behavior:** a query that combines queryables of different context instances throws `InvalidOperationException`
  ("EF Micro: cannot use multiple context instances within a single query execution. ... Ensure the query uses a single
  context instance."), like EF Core. This covers a set or query captured in a closure (`otherDb.Items`, a variable
  holding `otherDb.Items.Where(...)`), and sets embedded by operators (`Concat`, `Union`, `Join`, ... with another
  instance's set), for queries, `ToQueryString`, `ExecuteUpdate` and `ExecuteDelete`. It is thrown before any SQL is
  sent. Before, the other instance's part silently ran on the executing instance (its connection, transaction and filter
  values). Combining queryables of one instance is unchanged, and a context captured by the model's query filters is
  still rebound to the executing instance (FLT-3).
- **How:** `MicroSet<T>.Expression` is now a root bound to its context instance (one per set object, created on first
  use). Equality and hashing still ignore the context, so cached shapes and plans are shared by all instances; the
  extractor and the shape cache store the context-free root, so caches never keep a context alive (tested).
- **Existing test changed:** `QueryShapeCacheTests.A_captured_query_is_inlined_whatever_it_holds` captured the set of a
  second context instance; it now uses a second set object of the same instance (`db.Set<Book>()`).
- **Docs / migration guide:** EF Core parity, mention the exception.

### 6. `IgnoreQueryFilters()` scope (documented only)

- `IgnoreQueryFilters()` (all filters or named ones) applies to the whole query, as in EF Core: every entity type the
  query reads, also when the call is inside a subquery or on one operand of `Concat`/`Union`. With tenant filters,
  `IgnoreQueryFilters()` anywhere in a query removes tenant isolation for all of it. The XML docs say this now.
- **Docs:** state it prominently in the query filter documentation (FLT-4) and the multi-tenancy guidance.

### 7. API gaps (decisions for the migration guide)

- **`AsNoTracking()`: added** as a documented no-op on `IQueryable<TEntity>` (returns the source unchanged), so EF Core
  code compiles. **`AsTracking()`: not added** (no query can track; a compile error is the honest answer).
- **`AddMicroContextFactory` registers the context type too: changed** to match EF Core 10's `AddDbContextFactory`
  (verified with EF Core 10): `TContext` is registered with `TryAdd`, created through `IMicroContextFactory<TContext>`,
  scoped, or transient when the factory is transient. An existing registration (e.g. from `AddMicroContext`) is kept.
- **Non-generic `ModelBuilder.Entity(Type)`: not added** (needs runtime generic instantiation; not NativeAOT-safe). Use
  `Entity<T>()`.
- **Schema-only builder APIs** (indexes, sequences, check constraints, default values for migrations, etc.): **not
  added**; EF Micro has no migrations or schema creation. Keep them in the EF Core model that owns migrations.
- **SQL Server `DbDataSource` overload: not added.** Microsoft.Data.SqlClient 6.1 has no `DbDataSource`
  implementation (`SqlClientFactory.Instance.CreateDataSource` returns the generic `System.Data.Common` wrapper, which
  just creates connections from the connection string), and EF Core's `UseSqlServer` has no `DbDataSource` overload either. SQL
  Server takes a connection string (pooled by SqlClient) or a `DbConnection`. **PRD CTX-5 wording to fix:** "accepts a
  connection string, a `DbDataSource` where the ADO.NET provider has one (PostgreSQL: `NpgsqlDataSource`), or an
  existing `DbConnection`".

### PRD §11 differences (A-5)

- Logged query duration and `db.client.operation.duration` = execution time (EF Core logs the same); EF Micro also logs
  the total time with the row count, which EF Core does not.
- Query spans are named `SELECT <table>` with `db.collection.name` for single-table queries.
- `error.type` uses the database error code (SQLSTATE / SQL Server error number) and `db.response.status_code`.
- `AsNoTracking()` is a no-op; there is no `AsTracking()`.

## S-5, A-2 follow-up: cache keys distinguish DateTime kind, offset and decimal scale

- **Bug (reviewer, proven on PostgreSQL 15 with TZ=Asia/Tokyo):** the plan cache (`ExpressionEqualityComparer`) and the
  shape cache (`QueryShapeCache`) compared constants with `object.Equals`, which ignores a `DateTime`'s Kind, a
  `DateTimeOffset`'s offset and a `decimal`'s scale, while S-5's constant parameters (`ConstantParameterizer.ConstantKey`)
  tell them apart. Dynamically built predicates (`Expression.Constant(dateTime)`, as OData, dynamic LINQ and predicate
  builders produce) then reused the plan, and so the value, of the first constant with the same ticks:
  - UTC first: a later Unspecified value against `timestamptz` ran instead of being refused (D-23);
  - Unspecified first: a later UTC value was refused;
  - Local first: a later UTC value with the same ticks was sent as the Local instant (wrong rows, 5 instead of 4);
  - the same for a `DateTimeOffset` with another offset (SQL Server `datetimeoffset` keeps it) and a decimal with
    another scale (`1.0` vs `1.00`).
- **Fix:** one helper, `Query/ConstantValueEquality` (Kind + ticks, `EqualsExact` for offsets, value + scale for
  decimals; the hash includes them), used by both caches and by `ConstantKey`. Arrays and lists held in constants are
  compared by reference (unchanged), and `new[] { ... }` literals compare element constants with the same helper.
  Write plans (`ExecuteUpdate`/`ExecuteDelete`) use the same comparer, so they are covered. Query filters are compiled
  once per model and have no cache keyed by constant values.
- **Tests:** `Fixes/Infra/InfraConstantKeyTests` (unit: comparer equality and hash for each pair, plan and shape cache
  through `ToQueryString`; integration: five orders of Kinds on both providers, expectations computed from the machine's
  time zone, so the Local scenario is checked whatever the zone is; it fails without the fix under TZ=Asia/Tokyo).
- **Docs:** none beyond the D-23 rules; behavior now matches them for constants as for captured values.
