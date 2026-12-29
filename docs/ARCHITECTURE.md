# EF Micro: Implementation Architecture (V1)

This document is the contract for implementing [PRD.md](PRD.md). The PRD says **what** to build; this says **where and how**. If the two conflict, the PRD wins. In that case, update this document.

## 1. Repository layout

```
EfMicro.slnx
Directory.Build.props            # shared settings (see §2)
Directory.Packages.props         # central package management, all versions pinned here
src/
  Rarugitu.EfMicro/              # core library (net10.0)
  Rarugitu.EfMicro.Generator/    # Roslyn incremental source generator + analyzers (netstandard2.0)
  Rarugitu.EfMicro.SqlServer/    # SQL Server provider (net10.0)
  Rarugitu.EfMicro.PostgreSql/   # PostgreSQL provider (net10.0)
tests/
  Rarugitu.EfMicro.Tests/                 # unit tests: model building, SQL text per provider, no database
  Rarugitu.EfMicro.IntegrationTests/      # real databases via Testcontainers (net10.0;net11.0)
  Rarugitu.EfMicro.Generator.Tests/       # generator/analyzer tests
samples/
  Rarugitu.EfMicro.AotSample/    # NativeAOT console app exercising every V1 feature (PostgreSQL or SQL Server build)
benchmarks/
  Rarugitu.EfMicro.Benchmarks/   # BenchmarkDotNet vs Dapper, EF Core 10, linq2db
```

The core package ships the generator in `analyzers/dotnet/cs`. Inside the repo, projects reference the generator as `<ProjectReference ... OutputItemType="Analyzer" ReferenceOutputAssembly="false" />`.

## 2. Build settings

- Libraries target `net10.0` only. Integration tests target `net10.0;net11.0`. The installed SDK is 11.0.x, and the .NET 10 runtime is also installed. `global.json` doesn't pin an SDK; CI also builds the libraries and the AOT sample with the .NET 10 SDK (in a worktree whose `global.json` pins it, SourceLink off because SDK 10's SourceLink rejects SHA-256 commit IDs), so neither C# 15 nor SDK 11-only MSBuild can creep in.
- `Nullable=enable`, `LangVersion=latest`, `ImplicitUsings=enable`, `TreatWarningsAsErrors=true` in `src/`.
- `IsAotCompatible=true` on all `src/` runtime libraries. This turns on the trim, AOT and single-file analyzers, and **zero warnings is a hard requirement**.
- No `Reflection.Emit`, no `Assembly.GetTypes()` scanning, no `MakeGenericType`/`MakeGenericMethod` on runtime-chosen types without proper annotations.
- The generator references `Microsoft.CodeAnalysis.CSharp` **4.14.0**, so it works with the .NET 10 SDK compiler too.
- `global.json` opts `dotnet test` into Microsoft.Testing.Platform (`"test": { "runner": "Microsoft.Testing.Platform" }`). The .NET 10+ SDK no longer runs xunit.v3 projects through VSTest. Run tests with `dotnet test` from the repository root, or `dotnet test --project <path>`.
- Package versions (central management): Microsoft.Data.SqlClient 6.1.8 and Npgsql 10.0.4 (the driver majors EF Core 10 and its providers use, so an app that also references EF Core gets one driver version; raise them to a newer major only with the .NET major), Microsoft.Extensions.* 10.0.x (the library targets net10.0, so use the latest 10.0.x and not 11.x), xunit.v3 4.0.4, xunit.runner.visualstudio 4.0.2, Microsoft.NET.Test.Sdk 18.13.0, Testcontainers.PostgreSql/MsSql 4.17.0, BenchmarkDotNet 0.15.8, Dapper 2.1.100, EF Core 10.0.16, Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4, linq2db 6.6.0.

## 3. Namespaces

| Namespace | Contents |
|---|---|
| `Rarugitu.EfMicro` | Everything a user types: `MicroContext`, `MicroSet<T>`, options and builders, `ModelBuilder` and the builders, queryable extensions, `MicroFunctions`, attributes, exceptions, DI extensions, `UseSqlServer`/`UseNpgsql` extension methods |
| `Rarugitu.EfMicro.Metadata` | Read-only model: `IModel`, `IEntityType`, `IProperty`, `INavigation`, `IComplexProperty`, `ValueConverter` |
| `Rarugitu.EfMicro.Query` | LINQ pipeline: parameter extraction, plan cache, translation, shapers |
| `Rarugitu.EfMicro.Query.Sql` | SQL syntax tree (§6) |
| `Rarugitu.EfMicro.Update` | Entity writes (insert/update/delete commands) |
| `Rarugitu.EfMicro.Storage` | Connections, transactions, command execution, type mapping |
| `Rarugitu.EfMicro.Providers` | Provider SPI (§7), public but marked `[Experimental("EFMICRO001")]` |
| `Rarugitu.EfMicro.Diagnostics` | Logging events, `ActivitySource`, `Meter` |
| `Rarugitu.EfMicro.Internal` | Generated-code contract (§8), `[EditorBrowsable(Never)]` |

Everything not meant for users is `internal`. The provider assemblies get `InternalsVisibleTo` only where unavoidable; prefer the public SPI.

## 4. Public API (shape is fixed; mirror EF Core 10 names)

```csharp
public abstract class MicroContext : IDisposable, IAsyncDisposable
{
    protected MicroContext(MicroContextOptions options);
    protected MicroContext();                                    // then OnConfiguring must configure a provider
    protected virtual void OnConfiguring(MicroContextOptionsBuilder optionsBuilder);
    protected virtual void OnModelCreating(ModelBuilder modelBuilder);
    protected virtual void ConfigureConventions(ModelConfigurationBuilder configurationBuilder);
    public MicroSet<TEntity> Set<[DynamicallyAccessedMembers(Entity)] TEntity>() where TEntity : class;
    public IModel Model { get; }
    public Task<MicroTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);
    public Task<MicroTransaction> BeginTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken = default);
    public MicroTransaction? CurrentTransaction { get; }                 // also set by UseTransaction (a non-owning wrapper)
    public MicroContext UseTransaction(DbTransaction? transaction);      // external ADO.NET transaction (TX-4)
}
// MicroSet<T> deliberately does NOT implement IAsyncEnumerable<T>: .NET 10 ships System.Linq.AsyncEnumerable, and a type
// implementing both IQueryable<T> and IAsyncEnumerable<T> makes every `db.Products.Where(...)` call ambiguous (CS0121).
// `await foreach` still works through the public GetAsyncEnumerator method, and AsAsyncEnumerable() returns the interface.
// Composed queries (the result of Where, OrderBy, ...) are typed as IQueryable<T>, so their runtime class may implement both.
// MicroSet<T> properties on a derived context may be auto-properties ({ get; set; } / { get; init; });
// the base constructor initialises them (generated code when available, otherwise trim-safe reflection on the context type).

public sealed class MicroSet<TEntity> : IQueryable<TEntity>, IOrderedQueryable<TEntity> where TEntity : class
{
    IAsyncEnumerator<TEntity> GetAsyncEnumerator(CancellationToken cancellationToken = default); // pattern-based `await foreach`
    ValueTask<TEntity?> FindAsync(params object?[]? keyValues);
    ValueTask<TEntity?> FindAsync(object?[]? keyValues, CancellationToken cancellationToken);
    Task InsertAsync(TEntity entity, CancellationToken cancellationToken = default);
    Task InsertRangeAsync(IEnumerable<TEntity> entities, CancellationToken cancellationToken = default);
    Task UpdateAsync(TEntity entity, CancellationToken cancellationToken = default);
    Task UpdateAsync<TProperties>(TEntity entity, Expression<Func<TEntity, TProperties>> properties, CancellationToken cancellationToken = default); // WRT-9
    Task DeleteAsync(TEntity entity, CancellationToken cancellationToken = default);
}

public sealed class MicroTransaction : IAsyncDisposable, IDisposable   // CommitAsync, RollbackAsync, savepoints, DbTransaction
public class MicroContextOptions / MicroContextOptions<TContext>
public class MicroContextOptionsBuilder / MicroContextOptionsBuilder<TContext>
    // UseLoggerFactory, EnableSensitiveDataLogging, UseNamingConvention(NamingConvention),
    // UseSnakeCaseNamingConvention, UseLowerCaseNamingConvention
public enum NamingConvention { AsIs, SnakeCase, LowerCase }

// Provider entry points (in the provider assemblies, namespace Rarugitu.EfMicro):
UseSqlServer(string connectionString, Action<SqlServerOptionsBuilder>? = null)
UseSqlServer(DbConnection connection, ...)
UseNpgsql(string connectionString, ...), UseNpgsql(NpgsqlDataSource dataSource, ...), UseNpgsql(DbConnection connection, ...)

// DI (namespace Rarugitu.EfMicro, in the core assembly):
services.AddMicroContext<TContext>(Action<MicroContextOptionsBuilder<TContext>> configure, ServiceLifetime contextLifetime = ServiceLifetime.Scoped)
services.AddMicroContextFactory<TContext>(...)            // IMicroContextFactory<TContext>.CreateContext(); also registers TContext (TryAdd)

// Queryable extensions (static class MicroQueryableExtensions), with EF Core 10 signatures:
ToListAsync, ToArrayAsync, ToDictionaryAsync, FirstAsync, FirstOrDefaultAsync, SingleAsync, SingleOrDefaultAsync,
LastAsync, LastOrDefaultAsync, AnyAsync, AllAsync, CountAsync, LongCountAsync, SumAsync, MinAsync, MaxAsync,
AverageAsync, ContainsAsync, AsAsyncEnumerable,
Include / ThenInclude (IIncludableQueryable<TEntity, TProperty>), AsSplitQuery, AsSingleQuery,
IgnoreQueryFilters(), IgnoreQueryFilters(IReadOnlyCollection<string> filterNames), TagWith(string), ToQueryString(),
AsNoTracking() (a no-op, so EF Core code compiles; there is no AsTracking()),
ExecuteUpdateAsync(Action<UpdateSettersBuilder<TSource>> setPropertyCalls, CancellationToken),
ExecuteDeleteAsync(CancellationToken)

public static class MicroFunctions { bool Like(string? matchExpression, string? pattern); bool Like(string?, string?, string? escapeCharacter); }
// Attributes: PrimaryKeyAttribute, KeylessAttribute, PrecisionAttribute, UnicodeAttribute
// Exceptions: MicroException (base), MicroUpdateException (EntityType, KeyValues, EntityIndex), MicroConcurrencyException
```

Model building (EF names): `ModelBuilder.Entity<T>()`, `Entity<T>(Action<EntityTypeBuilder<T>>)`, `ApplyConfiguration<T>(IEntityTypeConfiguration<T>)`, `Ignore<T>()`. `EntityTypeBuilder<T>` has: `ToTable(name, schema)`, `ToView`, `HasKey`, `HasNoKey`, `Property`, `Ignore`, `HasOne(...).WithMany(...)/WithOne(...).HasForeignKey(...)`, `HasMany(...).WithOne(...).HasForeignKey(...)`, `ComplexProperty(...)`, `HasQueryFilter(filter)`, `HasQueryFilter(name, filter, applyToWrites: false)`, `HasTrigger(name)`. `PropertyBuilder<TProperty>` has: `HasColumnName`, `HasColumnType`, `HasConversion<TProvider>()`, `HasConversion(ValueConverter)`, `HasConversion<TProvider>(toProvider, fromProvider)`, `IsRequired`, `HasMaxLength`, `HasPrecision`, `IsUnicode`, `IsRowVersion`, `IsConcurrencyToken`, `ValueGeneratedOnAdd`, `ValueGeneratedOnAddOrUpdate`, `ValueGeneratedNever`. `ModelConfigurationBuilder.Properties<T>().HaveConversion<...>()`.

Public facades (`MicroContext`, `MicroSet<T>`, the extension classes) stay **thin**. They delegate to internal services (`IQueryPipeline`, `IUpdatePipeline`, `IConnectionManager`) so each area can be implemented in its own folder.

## 5. Runtime services per context type

A context **type** gets one immutable `ContextServices` bundle, built lazily, cached in a static dictionary by context type and then by `provider.ServiceCacheKey` and naming convention (a short copy-on-write list; start-up caches are keyed by reference types, because collections keyed by value types are JIT-compiled at cold start), and thread-safe. It holds the `IModel`, provider (for translation), type mapping source, query pipeline with its plan cache, and update pipeline. A failed model build is not cached. Model finalization collects every validation error before it throws: keys, relationships (an FK property found by convention serves one navigation), constructor binding, collection navigations that can be neither filled nor replaced, recursive complex types, facets (max length, precision only on types whose store type takes one, scale only on `decimal`) and names, abstract types, duplicate columns (`DatabaseProvider.IdentifierComparer`), query filters that can't be rebound to the context (FLT-3), write filters with navigations (FLT-5), and the provider's own checks (`ValidateModel`).

The logger is **not** in the bundle: it lives on `MicroContextOptions` (created lazily per options instance), because the `ILoggerFactory` and the sensitive-data flag are per-options settings and DI may give different context registrations different factories. Connection details (connection string, data source, `DbConnection`, command timeout) also always come from the instance's own options, never from the cached provider.

A context **instance** holds only: a reference to the bundle, the options, the current transaction/connection state, and a concurrency guard. Creating one must be O(1) (CTX-3).

Connections (CTX-4, TX-1..TX-6):
- With no transaction, every operation opens its own connection (from `DbDataSource`, or a new pooled `SqlConnection`) and disposes it afterwards. That makes concurrent operations safe.
- With a `MicroTransaction`, `UseTransaction` or an ambient `TransactionScope` active, operations must not overlap: a second concurrent operation throws `InvalidOperationException("A second operation was started on this context instance while a transaction is active...")` (TX-3). With an explicit transaction every operation uses its connection; in a scope each operation still opens its own (enlisted) connection, and the guard is per ambient transaction and taken only when the new connection enlists (`EnlistsInAmbientTransaction`), so flows with another ambient transaction (`RequiresNew`), none (`Suppress`), or `Enlist=false` connections may still overlap. A user-supplied connection keeps its one-connection guard. Commit, rollback and savepoint calls are operations for TX-3. `UseTransaction` wraps the external transaction in a non-owning `MicroTransaction` (`CurrentTransaction`): committing or rolling back through it acts on the external transaction, disposing it only stops the context from using it.
- Disposing a context or a transaction while an operation runs in the transaction (a command on another thread, or a query still being enumerated) never touches the busy connection and never waits: it throws `InvalidOperationException`, detaches the transaction at once, and the operation's connection lease rolls it back and releases the connection when the operation ends. A failed commit or rollback also ends the transaction.
- When the user supplies a `DbConnection`, EF Micro never disposes it. It opens the connection if it's closed and restores the previous state afterwards. If it is already open inside an ambient `TransactionScope`, it is enlisted explicitly (TX-5); connections opened inside a scope enlist on their own. `UseTransaction` rejects a transaction that belongs to a different configured connection. When the configured connection has a transaction EF Micro was not given, `InsertRangeAsync` cannot begin its own, and SqlClient rejects every command without it (`DatabaseProvider.RequiresTransactionOnCommands`); the lease (`ConnectionLease.ExplainCommandError`) turns such an `InvalidOperationException` on an already open user connection, outside any EF Micro transaction or scope, into one that keeps the provider's message and points to `UseTransaction`. Only failed commands pay for the check. Npgsql runs the commands in the connection's transaction.
- Multi-statement writes (`InsertRangeAsync`) are atomic as a whole (TX-1): an implicit transaction when none is active, a savepoint in the user's transaction or, on a connection enlisted in an ambient `TransactionScope`, a savepoint sent as statements (a connection with `Enlist=false` gets an implicit transaction; `DatabaseProvider.EnlistsInAmbientTransaction` reads the connection string).
- Every entity write inside the user's transaction (`InsertAsync`, `UpdateAsync`, `DeleteAsync`, `InsertRangeAsync`) gets a savepoint (`__EFMicroSavepoint`), so a failure undoes only that write and the transaction stays usable, also on PostgreSQL. On PostgreSQL (`SupportsSavepointStatements`) the `SAVEPOINT`/`RELEASE SAVEPOINT` statements travel in the write's own command, so a successful write costs no extra round trip (one, when a value converter reads a generated value back: it can throw after the write, so the savepoint is released afterwards); only a failure that reached the database sends `ROLLBACK TO SAVEPOINT`/`RELEASE SAVEPOINT`. On SQL Server `SqlTransaction.Save` adds a round trip (there is no release). Set-based writes and queries get no savepoint. `InsertAsync`, `UpdateAsync` and `DeleteAsync` complete their savepoint before the interceptors' executed hooks run, so an exception from a hook doesn't undo the write; `InsertRangeAsync` runs its hooks inside the range's atomic write, so a throwing hook undoes the range.
- In an ambient `TransactionScope` an enlisted connection has no `DbTransaction`, so savepoints are sent as statements (`CreateSavepointSql`, `RollbackToSavepointSql`, `ReleaseSavepointSql`). On PostgreSQL (`SupportsSavepointStatements` also covers enlisted connections, where Npgsql runs a real local transaction) writes get the same savepoints as in a transaction: single-row writes in their own command, `InsertRangeAsync` with separate `SAVEPOINT` and `RELEASE SAVEPOINT` commands (two round trips). On SQL Server single-row writes need none (a failed statement is undone on its own and doesn't abort the transaction), but SQL Server runs the statements of a batch after a failing one and keeps earlier batches, so `InsertRangeAsync` sends `SAVE TRANSACTION` first (`SupportsSavepointsInAmbientTransaction`; one round trip, no release statement) and `ROLLBACK TRANSACTION` to it on failure. A SQL Server transaction with a savepoint cannot be promoted to a distributed one (error 3933), and the savepoint lives until the transaction ends, so the SQL Server provider makes none when `TransactionManager.ImplicitDistributedTransactions` is enabled (off by default; promotion throws then anyway). When the savepoint statement fails (SQL Server error 627 in a promoted, distributed transaction; not testable without MSDTC, covered by unit tests with a fake connection), or the provider has no savepoint statements, a failed range rolls back the ambient transaction (`AtomicWriteKind.RollbackScopeOnFailure`), so none of its rows can be committed. When an operation on an enlisted connection doesn't end cleanly (the same lease tracking as the commit check below), EF Micro asks `DatabaseProvider.IsTransactionAborted(Async)` (PostgreSQL: `SELECT 1`, looking for 25P02; SQL Server: `SELECT XACT_STATE()` other than 1, after errors that roll back the transaction, such as a failed conversion or any error under `XACT_ABORT ON`; default false) and, if the transaction was aborted, rolls back the ambient transaction (`Transaction.Rollback(exception)`), so completing the scope throws `TransactionAbortedException` instead of committing nothing silently, and later operations in the scope fail (on SQL Server they would otherwise run without a transaction and be kept).
- On PostgreSQL `CommitAsync` checks that the transaction is not aborted (a `SELECT 1` in it) before `COMMIT`, and throws instead of reporting PostgreSQL's silent rollback as success. The check runs only when the transaction may be aborted: an operation in it did not end cleanly (a failed command not undone by a savepoint, a timeout, a cancellation), a user savepoint call failed, `MicroTransaction.DbTransaction` was read, or other code could use the connection (a user-supplied `DbConnection`, command interceptors, `UseTransaction`). `DatabaseProvider.CommitTransactionAsync(transaction, mayBeAborted, …)` is the hook.
- `MicroTransaction` exposes `CreateSavepointAsync`/`RollbackToSavepointAsync`/`ReleaseSavepointAsync` (TX-6). `DbTransaction.SupportsSavepoints` is not consulted: SqlClient reports `false` but implements savepoints.

## 6. Query pipeline (`Query/`, `Query/Sql/`)

1. **Parameter extraction.** `Skip`/`Take` counts (always constants in the tree, because `Queryable` wraps the int) become parameters named `__p_N`, as in EF Core, so paging reuses one plan; `First`/`Single` limits stay literals (`TOP(1)`, `LIMIT 2`). Enum conversions and nullable lifting stay outside extracted parameters, so an enum parameter gets the column's mapping and value converter. Walk the expression and replace every evaluatable subtree (closure field access, locals, method calls not depending on query roots or lambda parameters) with a `QueryParameterExpression(name, type)`, collecting the values. Constants written in the query stay constants in the tree (and in the shape key); after translation, `ConstantParameterizer` sends those that can carry user data as parameters `__0`, `__1`, … (S-5, QRY-9). Query filters are bound once, at model finalization: `FilterContextBinder` turns every access chain whose value is the context instance that built the model (closure fields, configuration-class fields, `object`-typed chains) into a constant holding it, and reports chains it can't rebind as model errors. A value passed to a getter, method or delegate is searched breadth-first through every object reachable by instance fields (visited set; strings, primitives, arrays, reflection objects and other contexts not searched; the search gives up after 100,000 objects and then treats the value as not holding the context). A captured EF Micro query (a field or property chain of an `IQueryable` type whose value has a `MicroQueryProvider`, including the context's own sets) is replaced by its expression and bound like the rest of the filter, so it becomes a subquery with the executing context's values; a captured query typed `IEnumerable<T>` is a model error. Queries of other providers stay values. Any other access chain that starts at a constant object (a closure, a configuration class) is a captured value and a model error, unless it is inside `MicroFilter.Shared(...)`, which the binder removes; the model finalizer logs those (event 20600). `FilterCaptureAnalyzer` (EFM1014) reports the same at build time for filters written as lambdas; it stays silent where the captured object may be the context. At execution a constant holding that context is **rebound to the executing context instance** (FLT-3).
2. **Plan cache.** Key on the parameterized expression's structural shape (a custom `ExpressionEqualityComparer`) plus the options that affect translation (ignored filters, split). `TagWith` text is not part of the key: it is extracted like a value (never a SQL parameter) and the plan renders the `-- tag` lines in front of the statement per execution, so queries that differ only in their tags share a plan. Constants are compared with `ConstantValueEquality` (also used by S-5's parameters): `DateTime` Kind, `DateTimeOffset` offset and `decimal` scale are part of a constant's identity and hash, so a dynamically built predicate never reuses a plan built for a value that only looks equal. A hit does no translation work (QRY-10). In front of it, a **shape cache** (`QueryShapeCache`) keys on the expression as the user built it: one read-only pass finds the subtrees step 1 would extract ("slots") and hashes everything else, captured values excluded. A hit compares the trees, evaluates the slots exactly as step 1 does and reuses the plan and parameter names, so a warm query neither rebuilds the tree nor hashes the parameterized one. A shape is cached only when a regular extraction took its values from exactly those slots (captured queries are cached only when they are a bare `MicroSet<T>`); cached trees hold no captured values. A shape can hit only for a query whose plan is cached, so a pipeline starts using the shape cache when the plan cache first returns a plan it compiled before. Until a query runs again, queries neither look for nor analyze their shapes, so the first queries of a process don't JIT-compile the analysis (cold start, PRD §9).
   - **Bounds.** The query plan cache, the shape cache and the `ExecuteUpdate`/`ExecuteDelete` plan cache of a `ContextServices` hold at most 10,000 entries each (`PlanCache<T>.MaxEntries`, `Query/QueryCacheEviction.cs`). Beyond that they evict with a second-chance (clock) scheme: a hit only sets a bit on the entry (no lock, no reordering); adding to a full cache takes a lock and replaces the first entry not used since the clock hand last passed it, so new one-off entries go before entries in regular use. The first eviction logs warning 20520 (`Rarugitu.EfMicro.Query.QueryCacheFullWarning`), once per cache and logger factory. The meter reports `rarugitu.efmicro.query.cache.entries` and `rarugitu.efmicro.query.cache.misses`, tagged with the cache kind (`query_plan`, `query_shape`, `write_plan`), the context type and `db.system.name`.
   - **Context instances.** `MicroSet<T>.Expression` is a query root bound to its context instance (one per set object). Equality and hashing ignore the context, so all instances share shapes and plans, and the caches store the context-free root, so they never keep a context alive. Parameter extraction throws when a query combines roots of different instances (a captured `otherDb.Items`, a `Concat` with another instance's set), before any SQL is sent; contexts captured by query filters are rebound as above (FLT-3).
3. **Preprocessing.** Normalize (inline `Queryable.Where` chains etc.), apply global query filters to every entity reference (top level, navigation joins, Include, subqueries) unless ignored, expand navigations into joins or subqueries, and collect Include trees.
4. **Translation** into the SQL syntax tree (`SelectExpression`) plus a **shaper**: an expression that builds results from a `DbDataReader` and is compiled to a delegate (interpreted under NativeAOT). Anything untranslatable throws `InvalidOperationException` with the expression text, the reason and a hint (QRY-8). C# without a translation can stay only in the final projection. `PlanCompiler` tells what shapes the result from what computes a value, and keeps the latter in `QueryPlan.ClientEvaluation`. Contexts with different options share plans, so whether the code may run is checked per execution, before any SQL is sent. The analyzer behind EFM1012 (`ClientEvaluationAnalyzer`) applies the same rules to the source; a generator test runs every public member of the common BCL types through both and compares the results.
   - **Pushdown.** An operator that would change the rows of a query that already has `LIMIT`/`OFFSET`, `DISTINCT`, `GROUP BY` or a set operation wraps that query in a derived table first: joins (`Join`, `LeftJoin`, `RightJoin`, `GroupJoin`), `SelectMany` (navigation, correlated query, cross join, `DefaultIfEmpty`), a `Select` after `Distinct`, `Select` or `Include` reading a required navigation to a filtered entity (its INNER JOIN drops rows, so the page is taken first, as in EF Core), and `Where`/`OrderBy`/`Skip`/`Take`/aggregates. Optional navigations (LEFT JOINs keep every row) are joined directly to a paged query. The outer ordering stays outside the derived table.
   - **GroupBy on constants.** A key made only of constants or captured values is projected as columns of a derived table (`SELECT …, 1 AS c`) and grouped by those columns, as EF Core does: SQL Server rejects a constant in `GROUP BY`, and PostgreSQL reads an integer there as a column position.
   - **Collections in a single query** are joined with LEFT JOIN (or OUTER APPLY / LEFT JOIN LATERAL). A collection whose filter reads a reference navigation (a filtered Include such as `c.Orders.Where(o => o.Shipper.Name == …)`) is joined as a derived lateral table that holds the navigation join and the filter. An included element whose required principal is filtered out is dropped inside the collection's query, after the collection's own paging, in single and split queries; that reference is joined again outside the collection to read its values. Split queries use inner joins.
   - **Row identifiers.** Identifiers of non-entity rows are the Distinct columns, the GroupBy keys, the set-operation columns and the keys of the optional side of a left join; NULL is a valid part of them, and identifier values compare NULL equal to NULL. "No element" in a single-query collection is detected by a marker: the joined table's key for a plain table join, otherwise a constant `1` projected by the derived table. A NULL marker means no element.
   - **Client code over collections.** When the final projection runs client code (a method call, a constructor, a member initializer) over a value that holds a collection filled by later rows, the shaper is split in two: a capture step reads the row's values (entities, scalars, started collections) into an array, and a finish step (`QueryPlan.Finish`, `CollectionNode.Finish`) runs the client code when the result (and, for nested collections, the element) is complete (QRY-8). Anonymous types and plain bindings only store references and need no deferral, unless they hold a `ToArray()` collection: an array is filled as a `List<T>` and copied to `T[]` in the finish step, so whatever holds it is deferred.
5. **SQL generation.** The provider renders the tree to a string once per plan. Binary operands are parenthesized from the dialect's own precedence table (`QuerySqlGenerator.GetPrecedence`; T-SQL puts `&`, `|`, `^` at the level of `+`/`-`); a right operand keeps its parentheses unless it is the same associative operator. Parameters that are collections (`Contains`) are rendered per execution: SQL Server expands them to `IN (@p0_0, …)`, padded to powers of two (and switches strategy when the 2,100-parameter limit is near); PostgreSQL uses `= ANY(@p)` with an array parameter.
6. **Execution and materialization.** Results are materialized with per-query identity resolution (REL-4), and Include collections are fixed up, including inverse navigations (REL-3), through `NavigationCollectionAccessor` (§8). The typed fast path of the entity materializer retries a row with the checked path only for the provider's read errors (`InvalidCastException`, `OverflowException`, `SqlNullValueException`); an exception from a constructor, setter or converter propagates at once, so user code never runs twice for a row. NULL in a non-nullable property (reference types included) is an error, and converter failures are wrapped in an error that names the column and the property.

SQL syntax tree (`Query.Sql`), immutable nodes with a visitor:

- `SelectExpression` (projections, tables, predicate, group by, having, orderings, offset, limit, distinct, tags)
- tables: `TableExpression`, `JoinExpression` (Inner, Left, Cross, OuterApply/lateral), `SetOperationExpression` (Union/Concat/Intersect/Except)
- scalar nodes: `ColumnExpression`, `SqlParameterExpression`, `SqlConstantExpression`, `SqlBinaryExpression`, `SqlUnaryExpression` (Not, Negate, IsNull, IsNotNull, Convert), `SqlFunctionExpression`, `CaseExpression`, `InExpression` (values, parameter list, subquery), `ExistsExpression`, `LikeExpression`, `ScalarSubqueryExpression`, `ProjectionExpression`
- commands: `InsertCommand`, `UpdateCommand`, `DeleteCommand` (with returning columns), plus `UpdateFromQueryCommand` and `DeleteFromQueryCommand` for ExecuteUpdate/ExecuteDelete

Every scalar node carries its CLR type and its `TypeMapping`.

**Null semantics (QRY-7):** `a == b` with both sides nullable becomes `(a = b OR (a IS NULL AND b IS NULL))`, simplified when a side is known non-null or is a constant or parameter null. `!=` follows the same rules. Comparing to `null` becomes `IS NULL`.

**SQL Server has no boolean expressions in projections.** A boolean column used as a predicate becomes `col = CAST(1 AS bit)`. A predicate projected as a value becomes `CASE WHEN … THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END`. This conversion is a provider post-processing step.

## 7. Provider SPI (`Providers/`)

```csharp
public abstract class DatabaseProvider
{
    string Name; int MaxParameterCount; bool SupportsBooleanPredicatesInProjection;
    DbConnection CreateConnection(); DbDataSource? DataSource;
    TypeMappingSource TypeMappings;
    QuerySqlGenerator CreateQuerySqlGenerator();      // renders SelectExpression / *FromQueryCommand
    UpdateSqlGenerator UpdateSqlGenerator;            // renders Insert/Update/Delete with read-back
    IReadOnlyList<IMethodCallTranslator> MethodTranslators; IReadOnlyList<IMemberTranslator> MemberTranslators;
    SqlExpression PostProcess(SqlExpression)           // e.g. the SQL Server boolean conversion
    string DelimitIdentifier(string); string DefaultSchema;
}
```

Implemented additions to the SPI (all additive): `DatabaseProvider.Connection`, `CommandTimeout`, `MaxBatchSize`, `SqlExpressionFactory`, `RowVersionColumnName` (PostgreSQL: `xmin`), `ServiceCacheKey` (part of the `ContextServices` key) and `ValidateModel(IModel, ICollection<string>)` for provider-specific model errors (row-version types, decimal and fractional-seconds precision limits, text lengths and configured character/binary store types beyond the database's limits).

Added by the review fixes:

- `DatabaseProvider`: `SupportsSubqueriesInAggregates` (false on SQL Server: an aggregate over a subquery value is computed from a derived table, and so is a subquery in a GROUP BY key); `IdentifierComparer` for the duplicate-column check (`OrdinalIgnoreCase` by default, `Ordinal` on PostgreSQL); `EnlistsInAmbientTransaction(DbConnection)`; `RequiresTransactionOnCommands` (true on SQL Server, §5); `SupportsSavepointStatements`, `SupportsSavepointsInAmbientTransaction`, `CreateSavepointSql`/`ReleaseSavepointSql`/`RollbackToSavepointSql` and `CommitTransactionAsync(transaction, mayBeAborted, cancellationToken)` (§5); `GetNotNullViolationColumn(DbException)` for the generated-key hint (PostgreSQL: `PostgresException.ColumnName`; SQL Server: parsed from error 515); `IsTransactionAborted(Async)` for ambient scopes (§5); `GetErrorCode(DbException)` for `error.type` (default `SqlState`; SQL Server: the error number); `MayBeCancellation(DbException)` for errors of a command whose token is cancelled (default: no SQLSTATE or 57014, and no timeout; SQL Server: all but a list of error numbers); `GenerateGuidKey()` for client-generated `Guid` keys (MAP-10; default version 7, SQL Server: Guids whose bytes 10 to 15 and 8 to 9 hold a process-wide counter that starts at the current ticks and is incremented with `Interlocked`, so they sort in generation order the way SQL Server compares `uniqueidentifier`; `SqlServerOptionsBuilder.UseVersion7GuidKeys()` switches back to version 7).
- `SqlExpressionFactory` hooks: `DateArithmetic` (null when the database has no interval type), `DateDifferenceSeconds`, `IntervalSeconds`, `CharCode`, `CharFromCode`, `MinMax`, `Truncate`, `RoundToWhole`, `CastTruncatesFractions`, `ToText`, and the string-matching forms.
- `QuerySqlGenerator`: `GetPrecedence` (per-dialect operator precedence), `WriteCommandsSelectRowCount` (true on SQL Server: `ExecuteUpdate`/`ExecuteDelete` end with `SELECT @@ROWCOUNT;`).
- `TypeMapping.NormalizeProviderValue`, applied by `ToProviderValue` after the value converter on every path that sends a value (the PostgreSQL `DateTime` Kind rules use it), and `Storage.StoreTypeName`, the parser for configured store types (`HasColumnType`). All SQL tree nodes, including `SelectExpression` and the commands, derive from `SqlExpression`, so `PostProcess(SqlExpression)` applies to whole statements. Extra nodes: `SqlFragmentExpression` (raw SQL such as `*`), `OrderingExpression`, `SqlCommandExpression` (base of the commands) and `ColumnValueSetter`. Visitors in provider assemblies use the protected `SqlExpressionVisitor.VisitChildren(SqlExpression)` helper. Provider SQL generators live in `src/*/Query/`, provider update SQL generators in `src/*/Update/`.

- **SQL Server:** brackets, `OFFSET … ROWS FETCH NEXT … ROWS ONLY` (and `TOP` when there is no offset), `OUTPUT INSERTED.*`, and a trigger-safe read-back (a `SELECT` by key after the statement) when `HasTrigger` is configured (WRT-7). Batches insert several single-row `INSERT … OUTPUT` statements in one command so results stay in order. Statements whose row count EF Micro checks or returns and that read nothing back (updates, deletes, inserts without read-back, `ExecuteUpdate`/`ExecuteDelete`) end with `SELECT @@ROWCOUNT;`, because the ADO.NET rows-affected value includes rows written by triggers and is -1 under `SET NOCOUNT ON`.
- **PostgreSQL:** double quotes, `LIMIT/OFFSET`, `RETURNING`, the `xmin` system column as row version (`uint`), `#` for integer XOR, `LATERAL` joins, array parameters for `Contains`, and write batches as `;`-separated statements in one `NpgsqlCommand`. There are no provider-specific functions yet (PRV-4: no `ILIKE`).

### Writes (`Update/`)

- `UpdatePipeline` caches one `EntityWritePlans` per entity type: the single-row INSERT, batched INSERTs by row count, the UPDATE, the DELETE and partial UPDATEs by selected columns. All values are parameters (`@p0`, ...), so a warm write only reads the entity through the property accessors.
- `InsertRangeAsync` sends batches of single-row INSERT statements in one command (one result set per row, read in order), with as many rows as both `MaxBatchSize` and the parameter limit allow (`MaxParameterCount - 2`; sp_executesql's own parameters count on SQL Server). Generated values are written back only after the batch commits. Inserts store version counters as given.
- Store-generated properties (identity-like keys by convention, `ValueGeneratedOnAdd`, computed columns, row versions) are never sent by inserts, even when the entity holds a value; the database's value is written back. An insert that fails with a NOT NULL violation on such a key gets a hint in its `MicroUpdateException` message (`DatabaseProvider.GetNotNullViolationColumn`). Inserts without read-back check the inserted row count (PostgreSQL: the command's rows affected; SQL Server: `SELECT @@ROWCOUNT;` per statement): a row a trigger or rule skipped throws. When a batch reads results per statement, a failure is attributed to its entity (`MicroUpdateException.EntityIndex`, `KeyValues`); a PostgreSQL batch without read-back can't say which statement failed.
- `UpdateAsync` writes every column except keys, store-generated columns (including `ValueGeneratedOnAdd` ones) and the concurrency token, and reads back `OnAddOrUpdate`/row version columns. Version counters render as `SET [Version] = @pN + 1 ... WHERE ... AND [Version] = @pN`; the entity is incremented after success. 0 affected rows → `MicroConcurrencyException` with one message for a missing row, a changed token and a row outside a write filter (FLT-5); the key values are in the message only with sensitive data logging. A negative row count from the driver throws `MicroUpdateException` instead of counting as success. Provider errors are wrapped in `MicroUpdateException` with the provider exception as `InnerException`, for entity writes and for `ExecuteUpdate`/`ExecuteDelete` (`Update/WriteErrors.cs`); the provider message is copied only with sensitive data logging.
- `ExecuteUpdateAsync` increments `[ConcurrencyCheck]` version counters in the same statement (`SET … "Version" = "o"."Version" + 1`) unless a `SetProperty` call sets the counter. Set-based writes on keyless entity types throw before any SQL is sent. Write commands render joined derived tables (an explicit `Join(db.X.Where(…))`, a filtered entity) parenthesized and aliased.
- Partial updates (WRT-9) accept `e => e.A`, `e => new { e.A, e.B }`, complex properties (all their columns) and complex members (`e.Address.City`). C# does not allow tuple literals in expression trees (CS8143).
- SQL Server tables with `HasTrigger` (WRT-7): `OUTPUT` returns a row as it was before `AFTER` triggers ran, so inserts and updates read generated values back with a second statement, `SELECT ... FROM <table> WHERE @@ROWCOUNT = 1 AND <key> = @p`. An insert whose key the database generates, or rounds (a date or time key), outputs the key into a table variable (`OUTPUT INSERTED.<key> INTO @insertedN`, typed like the key column) and joins it instead. Outside a transaction such a write gets an implicit one (`UpdateSqlGenerator.ReadsBackSeparately`; two extra round trips), so no other writer's row version can be read back as this write's. A write whose row cannot be read back throws and is undone. That includes every insert through an `INSTEAD OF` trigger into a table with an identity key, also one the trigger stored: SQL Server does not tell its key. Updates without read-back and deletes append `SELECT @@ROWCOUNT;` on every table, not only with `HasTrigger` (`UpdateSqlGenerator.SelectsRowCount`).
- FLT-5 goes through `IWriteFilterTranslator` (`Update/IWriteFilterTranslator.cs`): `WriteFilter? Translate(IEntityType, string tableAlias, MicroContext)` returns the predicate (cached in the plan) and a `WriteFilter.AddParameterValues(MicroContext, IDictionary<string, object?>)` that evaluates the context-dependent parameters per execution. The filter's columns are qualified with the table's name, and no table of a subquery in the filter gets that name as its alias, so a correlated subquery always tests the written row. The current implementation reuses `ParameterExtractor` and `SqlTranslator`; it supports the entity's own columns, complex members, context members and captured values. A write filter that uses a navigation is a model validation error (reported on first use of the context); the write-time `NotSupportedException` remains as a fallback. Constants in write filters are sent as one parameter each. The SQL is generated once per plan, except on SQL Server for a filter over an in-memory collection (`Tenants.Contains(x.TenantId)`): its `IN` list depends on the values, so it is rendered per execution. The predicate is post-processed by the provider (SQL Server search conditions) through a wrapping `SelectExpression`.

### Diagnostics (`Diagnostics/`)

- `CommandScope` wraps one command: `IMicroCommandInterceptor` hooks (DIA-4, registered with `AddInterceptors`), a client `Activity` that is current while the command runs, metrics and the SQL log. Entity writes and `ExecuteUpdate`/`ExecuteDelete` use it (their span is named e.g. `UPDATE Orders`, with `db.collection.name`). Queries call the interceptors through `QueryCommandInterception` (allocation-free without interceptors): the executing hook runs before `ExecuteReader` and may change the command, the executed hook when the reader is closed (`RowsAffected` is the number of rows read, `Duration` includes reading), the failed hook only when executing the command fails; sync queries call the sync hooks. A query's span starts right before its command executes and is current while it executes, so the driver's span (Npgsql, or OpenTelemetry's SqlClient instrumentation) is its child, as for writes; it gets a `received-first-response` event when the reader opens and ends when the reader is closed. Once the reader is open, the caller's activity is current again, also during synchronous enumeration. A query's log line (event 20101) is written when the reader is closed: `Executed DbCommand (12ms, 30 rows read in 1215ms)`, with the execution time (until the reader opened, like EF Core) in `Elapsed` and the total time in `TotalElapsed`; `db.client.operation.duration` is the execution time. Writes keep `Executed DbCommand (12ms, 1 rows)`. An error thrown while reading rows (not while executing) is not recorded as a failed command. Single-table queries (a subquery over one table counts; no joins or set operations) are named `SELECT <table>` and carry `db.collection.name`; the interceptor's `TableName` stays null for queries.
- `ActivitySource`/`Meter` are named `Rarugitu.EfMicro` (`MicroDiagnosticNames`). Instruments: `db.client.operation.duration` (s), `db.client.response.returned_rows`, `rarugitu.efmicro.command.affected_rows`, `rarugitu.efmicro.command.errors`, `rarugitu.efmicro.query.cache.entries`, `rarugitu.efmicro.query.cache.misses`. Tags: `db.system.name` (`microsoft.sql_server`, `postgresql`), `db.namespace`, `db.operation.name` (`INSERT`, `BATCH INSERT`, `UPDATE`, `DELETE`, `SELECT`), `db.collection.name`, `db.operation.batch.size`, `server.address`, `server.port`, `error.type` and `db.response.status_code` (the database error code from `GetErrorCode`: SQLSTATE, or the SQL Server error number; other exceptions give the exception type in `error.type`), `db.query.text` (always: user-data values, captured or constant, are parameters and never part of the SQL text; parameter values appear only in logs with `EnableSensitiveDataLogging()`).

## 8. Generated-code contract (`Internal/`, used by the generator)

```csharp
public static class GeneratedCodeRegistry                    // [EditorBrowsable(Never)]; thread-safe
{
    static void RegisterEntity([DAM(Entity)] Type type, GeneratedEntityFlags flags, // what generated code calls,
        string members, Func<IReadOnlyList<GeneratedPropertyAccessor>> createProperties, // from one
        Func<object?[], object>? createInstance,                                     // [ModuleInitializer] per assembly
        Func<IReadOnlyList<GeneratedConstructor>>? createConstructors);
    static void RegisterEntity<[DAM(Entity)] T>(GeneratedEntityInfo<T> info);   // the same, from an object
    static void RegisterContext<TContext>(GeneratedContextInfo<TContext> info) where TContext : MicroContext;
    static void RegisterContextConfigurations(Type contextType, Action<ModelBuilder> applyConfigurations); // contexts generated code can't name
    static void RegisterCollectionElement<T>();              // value types projected into collections (NativeAOT)
    static bool TryGetEntity<[DAM(Entity)] T>(out GeneratedEntityInfo? info);
    static bool TryGetContext<TContext>(out GeneratedContextInfo<TContext>? info);
    // internal: FindEntity(Type) / FindContext(Type), used by the model builder
}
Entity registration: one EfMicro.Entities.g.cs per assembly has the only [ModuleInitializer], which calls the
  compact RegisterEntity once per entity and complex type that generated code can name, in ordinal order of the
  types' full names. Start-up JIT-compiles that one method and creates no generic instantiation per type, instead
  of one module initializer and one GeneratedEntityInfo<T> per type (cold start, PRD §9). The accessors and
  constructor factories are static methods of one EntityInfo_<type> class per type (EfMicro.Entity.<type>.g.cs),
  which EFM1010 also looks for; types generated code can't name keep a module initializer there that only
  preserves their members for reflection.
  - flags: Complete (IsComplete) and DeclaresNoAttributes: the type and its base types (other than object and
      ValueType) are declared in the generating compilation and declare no attributes, so the model builder skips
      looking for [Table], [Keyless], [PrimaryKey], [NotMapped] and [ComplexType] by reflection
      (GeneratedEntityInfo.MayHaveTypeAttributes).
  - members: one string, parsed on first use. Per member a flags character, then the name; members are
      separated by '\0'. Flags = 'A' + nullability (0 Unknown, 1 NotNull, 2 Nullable) + 4 when the accessor can
      set the member + 8 when the member declares no attributes (GeneratedMember.MayHaveAttributes = false): it has
      a setter (so no backing field's attributes count) and every property of its name in the type's hierarchy
      (overridden and hidden declarations included) is declared in the generating compilation without attributes.
      MemberEntry.GetAttribute then returns null without reflection. Declarations from other assemblies are never
      vouched for, as the assembly loaded at run time may differ from the one the generator saw, and neither are
      partial types and properties, as another source generator may add attributes to them. The runtime rejects
      a malformed list with an error that asks for a rebuild; it must keep accepting every list an older generator
      emitted (a library's generated code runs against the EF Micro version the application resolves, which is
      never older).
  - createInstance: the factory when the type's only bindable constructor is public and parameterless (the
      common case); createConstructors describes the candidates otherwise; both null = "use reflection".
GeneratedEntityInfo<T>(members, createProperties, constructors = null, isComplete = true)
  (or GeneratedEntityInfo<T>(properties, constructors, isComplete) with the accessors created up front)
  - Members: GeneratedMember(name, nullability, canSet) per accessor, which is all the model builder reads. The
      accessors come from createProperties (a static method of the generated class), called once on first use, so
      start-up neither JIT-compiles nor instantiates the typed accessors of every type (cold start, PRD §9).
      Constructor factories are named static methods too, so registration loads no closure class.
  - Properties: GeneratedPropertyAccessor<TDeclaring, TProperty>(name, getter, setter, nullability, collection)
      setter: direct for accessible setters; [UnsafeAccessor] for private/protected/init setters and for the
      backing field of get-only auto properties (or an explicit _name/m_name field), including members declared
      on generic base classes (through a nested generic accessor class, Setter_Id<TKey>, because the runtime
      resolves [UnsafeAccessor]s of constructed generic types only from a generic class) and mapped
      [Obsolete(error: true)] members. Members of base classes from other assemblies whose setter or backing
      field the generator can't see are left out, so the runtime reflects over them. Struct complex types use
      GeneratedStructPropertyAccessor (ref setter applied to the boxed value in place).
      nullability: NotNull/Nullable/Unknown from the declared annotations (NullabilityInfoContext is disabled
      in trimmed apps, so the core cannot read it at run time).
      collection: GeneratedCollectionFactory<TElement> for collection navigations: creates the declared shape
      (List, HashSet, Collection, ObservableCollection, array) and adds items without MakeGenericType. Include
      fix-up uses it through NavigationCollectionAccessor.
      [NotMapped] members get no accessor (a Fluent mapping of one uses the reflection accessor).
  - Constructors: every constructor the binder may pick (parameter names + types, Func<object?[], T> factory,
      IsPublic, implicit struct default). Private constructors and constructors of types with `required`
      members use [UnsafeAccessor(Constructor)]. null = "not described, use reflection".
  - IsComplete = false for types declared in other assemblies: only members whose setters are visible are
      described; a complete registration from that type's own assembly replaces a partial one.
GeneratedContextInfo<TContext>(sets, initializeSets, applyConfigurations)
  - Sets: (property name, entity type) for every MicroSet<T> property, in declaration order.
  - initializeSets: assigns auto-property sets (public/private/init setters, get-only via backing field);
      computed sets (`=> Set<T>()`) are left alone.
  - applyConfigurations: applies, before OnModelCreating runs, every IEntityTypeConfiguration<T> declared in
      the context's assembly whose T the context reaches (sets, reachable navigations and complex types, types
      named in OnModelCreating) and that has no constructor with parameters, in ordinal order of the classes'
      full names. Entity types the context configures by hand with a configuration class (ApplyConfiguration
      with any argument, or x.Configure(modelBuilder.Entity<T>()), in the context, its base contexts while
      every override calls base.OnModelCreating, or same-project helpers up to 3 calls deep; scanned per
      method body, not per execution path) get no automatic class. ModelBuilder.ApplyConfiguration skips a call
      only when the generated code already applied that class to that entity type for the context, so a hand
      application the generator can't see doesn't run it twice; every other call runs (a hidden direct
      x.Configure(builder) call is not covered). Contexts derived in another assembly do not inherit the
      classes. The generated method AppliedConfigurations(configuration0, entity0_0, ...), which nothing calls,
      records them in its signature, so that the analyzers of that assembly can report it (EFM1013).
Contexts that can't be registered (generic contexts, by generic type definition; private nested and file-local
  contexts, through Type.GetType(runtime name)) register only their configurations, with
  RegisterContextConfigurations; their sets are discovered by reflection.
Collection elements: one EfMicro.CollectionElements.g.cs per assembly calls RegisterCollectionElement<T>() for
  every value type that a query expression may project into a collection and generated code can name (the
  element type of sequence-typed subexpressions in lambdas converted to Expression<T> and in query
  expressions), except the
  common value types the runtime compiles in (bool, byte, short, int, long, float, double, decimal, Guid,
  DateTime, DateTimeOffset, DateOnly, TimeOnly, TimeSpan, char, and their nullable forms). The static calls
  make NativeAOT compile List<T>/HashSet<T> for them; other value types fail under NativeAOT with a message
  that names this method. Not registered: types with a type parameter anywhere in their name (nested in a
  generic type), file-local, inaccessible or [Obsolete(error: true)] types. The file suppresses the
  experimental and obsolete diagnostic IDs of the element types it names.
Records: queries read the constructor arguments of positional records as their members (ConstructedObject). The
  runtime recognizes a positional record by its compiler-generated Deconstruct method. One
  EfMicro.ConstructedRecords.g.cs per assembly keeps that method through trimming ([DynamicDependency] on an empty
  module initializer) for every record that a query expression constructs and for its base records, and the
  properties that override an abstract one. EfMicro.RecordMembers.g.cs has an [assembly: GeneratedRecordMember]
  for every parameter of a positional record of the assembly whose member the record declares itself or changes
  on its way to the base record: compiled code does not show that.
```

**Consumption.** `TypeBase.CreateAccessor` takes the generated accessor and otherwise falls back to `ReflectionPropertyAccessor`. Two more consumers work the same way: `ModelFinalizer.BindConstructors` (generated constructors, same selection rules) and nullability. `ContextServices` uses the generated set list and initializer, then applies the configurations. `NavigationCollectionAccessor` (`Internal/NavigationCollections.cs`) is the Include fix-up helper, one per navigation: it fills an existing collection that can be added to, creates a missing one with the declared shape (`List<T>` for list and read-only interfaces, `HashSet<T>` for set interfaces), and replaces one that can't be added to (an array, `[]` for an interface type, a read-only wrapper) through the setter, init accessor or backing field (`_kids`, `_Kids`, `m_kids`, or the compiler backing field). It uses the generated factory when there is one and the same shapes through shared generic code otherwise. Arrays are written once per result. `TypeDiscovery.ResolveMapped` returns the `[DynamicallyAccessedMembers]`-annotated `Type` from the registry. That is why the generated path needs no trimming suppressions. Only the reflection fallback (`AssumeMappedWithoutGeneratedCode`) still carries one.

**Generator rules.** The generator is an incremental generator. It runs a syntax-only predicate on class declarations with a base list, and its models are equatable records that hold no symbols. Edits that don't touch a model therefore reuse the cached output. It generates nothing unless the compilation references EF Micro and some non-abstract class derives from `MicroContext` (intermediate base classes included; generic contexts count: the types they reach get generated code, the context itself is not registered). Output is deterministic: `// <auto-generated/>`, `#nullable enable`, `global::` names only, `internal static` classes in `Rarugitu.EfMicro.Generated`, and one file per context and per reachable type. Class and file (hint) names keep at most the last 80 characters of the type name plus a hash of the full name, so `EmitCompilerGeneratedFiles` never hits the file name length limit. When a type isn't accessible from generated code (a private or protected nested type, a `file`-local type or a type nested in one, an `[Obsolete(error: true)]` type, a generic or abstract type), the generator emits no accessors for it. It emits a `[DynamicDependency]` preservation stub instead, naming the type as `Namespace.Outer.Inner` (the form ILC resolves; `Outer+Inner` gives IL2036), so the reflection fallback still works when trimmed. Contexts and types mapped this way are reported as EFM1009; types from other assemblies that are described only partly as EFM1010. Mapped `[Obsolete(error: true)]` members are reached through `[UnsafeAccessor]`s, which don't name them, and the diagnostics of `[Experimental]` or `[Obsolete(DiagnosticId = …)]` symbols the generated code uses (including the entity's and context's base types and the constraint types of generic base classes) are suppressed with `#pragma warning disable` in that file only. A context's `MicroSet<T>` property marked `[Obsolete(error: true)]` is initialized through `[UnsafeAccessor]`s of its accessors, or left to reflection. Configuration classes that can't be applied automatically are reported as EFM1007, generic contexts whose sets are bound to a type parameter as EFM1011 (see `docs/diagnostics.md`). Generated code is stamped `[GeneratedCode("Rarugitu.EfMicro.Generator", "<package version>")]`.

**Expression trees under NativeAOT.** For any operand type that isn't a primitive or an enum, `Expression.Equal`/`GreaterThan`/`Add`/... built without a `MethodInfo` find the operator (`op_Equality`, ...) by reflection. NativeAOT keeps reflection metadata only for methods something asks for. The lookup therefore fails with `InvalidOperationException: The binary operator GreaterThan is not defined for the types 'System.Decimal' and 'System.Decimal'`. Two callers hit this:

- The C# compiler, for `decimal` only, which it treats as built-in. The crash used to happen in user code such as `p => p.Price > 10m`.
- EF Micro itself, for example `FindAsync` on a `Guid` key.

`MicroSet<T>`'s constructor has a `[DynamicDependency]` on `Internal.ExpressionTreeSupport.PreserveOperators`. That method keeps the decimal arithmetic and comparison operators, plus the comparison operators of `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly` and `TimeSpan`. The generator does the same for user-defined operators on struct member types, such as strongly typed ids. No rd.xml or app-side setting is needed.

**Interceptor precompilation (not implemented; design note).** The generator would find `ToListAsync`/`FirstOrDefaultAsync`/`CountAsync`/... call sites whose receiver is a `MicroSet<T>` query chain built only from translatable operators, with lambdas that capture locals only. It would emit `[InterceptsLocation]` methods. Each method would extract the captured values with typed accessors, bind them to precomputed `DbParameter`s, run a constant SQL string and materialize through the generated accessors, so no expression tree is built or compiled at run time. The feature would be opt-in through `<EfMicroPrecompileQueries>true</EfMicroPrecompileQueries>`, exposed with `CompilerVisibleProperty`.

It has three prerequisites:

1. The translator can run at build time. The SQL text must not depend on run-time state other than the provider and the model, so the model would have to be built from syntax, or its runtime build reproduced in the generator.
2. A test harness checks that the SQL is identical to the runtime translator's for every precompiled shape.
3. Any query the generator can't prove translatable falls back to the runtime pipeline.

It was not started: (1) needs the query pipeline (owned by the Query workstream) to stabilize first.

## 9. Testing

- **Unit tests** (`Rarugitu.EfMicro.Tests`): model building and validation errors; SQL text for **both** providers (assert exact strings), without a database. This is the main safety net for SQL Server, because SQL Server can't run in the arm64 dev sandbox.
- **Integration tests** (`Rarugitu.EfMicro.IntegrationTests`): one shared abstract test suite per feature, with concrete subclasses per provider.
  - PostgreSQL always runs, through Testcontainers (`postgres:15` image; set `EFMICRO_PG_IMAGE` to override).
  - SQL Server runs when `EFMICRO_SQLSERVER=1` (CI on x64), using Testcontainers `mcr.microsoft.com/mssql/server:2022-latest`. Otherwise it is skipped with a clear reason (xunit v3 `Assert.Skip`).
  - Each fixture creates its schema with raw SQL scripts (tests may use raw SQL; the library doesn't).
  - Containers are shared per test collection. Tests isolate data by unique keys or by rolling back transactions.
- Every requirement ID in the PRD (CTX-*, MAP-*, QRY-*, …) has at least one test, named or traited with the ID.
- **AOT:** `samples/Rarugitu.EfMicro.AotSample` publishes with `PublishAot=true` with **zero warnings**, and running it exercises every V1 feature (exit code 0 = pass). It is built for one provider: PostgreSQL by default, SQL Server with `-p:SampleProvider=SqlServer`; CI publishes and runs both.
  The sample includes collection projections of an enum, `short`, `long?` and `DateOnly`, and runs in CI. The sample's own query code suppresses the compiler-side IL2026/IL3050 warnings of anonymous-type and member-init projections and array literals, with justifications (`AotJustification` in `SampleRunner.cs`): those warnings come from the C# compiler's expression-tree factory calls, not from EF Micro. Applications see them too; the README's NativeAOT notes list the workarounds. `Microsoft.Data.SqlClient` and `System.Configuration.ConfigurationManager` are not trim-clean, so the SQL Server build exempts their per-assembly summaries (IL2104/IL3053) and turns `InvariantGlobalization` off, which SqlClient requires. Warnings from the sample and from EF Micro (project references) are never summarized, so they still fail the build; the PostgreSQL build has no exemption.

## 10. Ownership during parallel work

| Area | Folders |
|---|---|
| Foundation | everything in §1–§5, public facades, metadata, SPI skeletons |
| Query | `src/Rarugitu.EfMicro/Query/**`, `src/*/Query/**` in providers, query tests |
| Update, storage, diagnostics | `src/Rarugitu.EfMicro/{Update,Storage,Diagnostics}/**`, `src/*/Update/**` in providers, write/transaction tests |
| Generator and AOT | `src/Rarugitu.EfMicro.Generator/**`, `src/Rarugitu.EfMicro/Internal/**`, `samples/**`, generator tests |
| Spec tests | `tests/Rarugitu.EfMicro.IntegrationTests/Spec/**` (black-box, written from the PRD) |

Changes outside your area must be small and additive (for example, a new internal member). Mention them in your final report.
