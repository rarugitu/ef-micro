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
  Rarugitu.EfMicro.AotSample/    # NativeAOT console app exercising every V1 feature against PostgreSQL
benchmarks/
  Rarugitu.EfMicro.Benchmarks/   # BenchmarkDotNet vs Dapper, EF Core 10, linq2db
```

The core package ships the generator in `analyzers/dotnet/cs`. Inside the repo, projects reference the generator as `<ProjectReference ... OutputItemType="Analyzer" ReferenceOutputAssembly="false" />`.

## 2. Build settings

- Libraries target `net10.0` only. Integration tests target `net10.0;net11.0`. The installed SDK is 11.0.x, and the .NET 10 runtime is also installed.
- `Nullable=enable`, `LangVersion=latest`, `ImplicitUsings=enable`, `TreatWarningsAsErrors=true` in `src/`.
- `IsAotCompatible=true` on all `src/` runtime libraries. This turns on the trim, AOT and single-file analyzers, and **zero warnings is a hard requirement**.
- No `Reflection.Emit`, no `Assembly.GetTypes()` scanning, no `MakeGenericType`/`MakeGenericMethod` on runtime-chosen types without proper annotations.
- The generator references `Microsoft.CodeAnalysis.CSharp` **4.14.0**, so it works with the .NET 10 SDK compiler too.
- `global.json` opts `dotnet test` into Microsoft.Testing.Platform (`"test": { "runner": "Microsoft.Testing.Platform" }`). The .NET 10+ SDK no longer runs xunit.v3 projects through VSTest. Run tests with `dotnet test` from the repository root, or `dotnet test --project <path>`.
- Package versions (central management): Microsoft.Data.SqlClient 8.0.0 (plus a direct reference to Microsoft.Bcl.Cryptography 10.0.16 in the SQL Server provider, because SqlClient brings in 10.0.15, which has advisory GHSA-jhxf-6qff-p2jg), Npgsql 11.0.0, Microsoft.Extensions.* 10.0.x (the library targets net10.0, so use the latest 10.0.x and not 11.x), xunit.v3 4.0.4, xunit.runner.visualstudio 4.0.2, Microsoft.NET.Test.Sdk 18.13.0, Testcontainers.PostgreSql/MsSql 4.17.0, BenchmarkDotNet 0.15.8, Dapper 2.1.100, EF Core 10.0.16, Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4, linq2db 6.6.0.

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
    public Task<MicroTransaction> BeginTransactionAsync(IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default);
    public MicroTransaction? CurrentTransaction { get; }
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

public sealed class MicroTransaction : IAsyncDisposable, IDisposable   // CommitAsync, RollbackAsync, DbTransaction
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
services.AddMicroContextFactory<TContext>(...)            // IMicroContextFactory<TContext>.CreateContext()

// Queryable extensions (static class MicroQueryableExtensions), with EF Core 10 signatures:
ToListAsync, ToArrayAsync, ToDictionaryAsync, FirstAsync, FirstOrDefaultAsync, SingleAsync, SingleOrDefaultAsync,
LastAsync, LastOrDefaultAsync, AnyAsync, AllAsync, CountAsync, LongCountAsync, SumAsync, MinAsync, MaxAsync,
AverageAsync, ContainsAsync, AsAsyncEnumerable,
Include / ThenInclude (IIncludableQueryable<TEntity, TProperty>), AsSplitQuery, AsSingleQuery,
IgnoreQueryFilters(), IgnoreQueryFilters(IReadOnlyCollection<string> filterNames), TagWith(string), ToQueryString(),
ExecuteUpdateAsync(Action<UpdateSettersBuilder<TSource>> setPropertyCalls, CancellationToken),
ExecuteDeleteAsync(CancellationToken)

public static class MicroFunctions { bool Like(string? matchExpression, string? pattern); bool Like(string?, string?, string? escapeCharacter); }
// Attributes: PrimaryKeyAttribute, KeylessAttribute, PrecisionAttribute, UnicodeAttribute
// Exceptions: MicroException (base), MicroConcurrencyException, MicroUpdateException
```

Model building (EF names): `ModelBuilder.Entity<T>()`, `Entity<T>(Action<EntityTypeBuilder<T>>)`, `ApplyConfiguration<T>(IEntityTypeConfiguration<T>)`, `Ignore<T>()`. `EntityTypeBuilder<T>` has: `ToTable(name, schema)`, `ToView`, `HasKey`, `HasNoKey`, `Property`, `Ignore`, `HasOne(...).WithMany(...)/WithOne(...).HasForeignKey(...)`, `HasMany(...).WithOne(...).HasForeignKey(...)`, `ComplexProperty(...)`, `HasQueryFilter(filter)`, `HasQueryFilter(name, filter, applyToWrites: false)`, `HasTrigger(name)`. `PropertyBuilder<TProperty>` has: `HasColumnName`, `HasColumnType`, `HasConversion<TProvider>()`, `HasConversion(ValueConverter)`, `HasConversion<TProvider>(toProvider, fromProvider)`, `IsRequired`, `HasMaxLength`, `HasPrecision`, `IsUnicode`, `IsRowVersion`, `IsConcurrencyToken`, `ValueGeneratedOnAdd`, `ValueGeneratedOnAddOrUpdate`, `ValueGeneratedNever`. `ModelConfigurationBuilder.Properties<T>().HaveConversion<...>()`.

Public facades (`MicroContext`, `MicroSet<T>`, the extension classes) stay **thin**. They delegate to internal services (`IQueryPipeline`, `IUpdatePipeline`, `IConnectionManager`) so each area can be implemented in its own folder.

## 5. Runtime services per context type

A context **type** gets one immutable `ContextServices` bundle, built lazily, cached in a static `ConcurrentDictionary<(context type, provider.ServiceCacheKey, naming convention), ...>`, and thread-safe. It holds the `IModel`, provider (for translation), type mapping source, query pipeline with its plan cache, and update pipeline. A failed model build is not cached.

The logger is **not** in the bundle: it lives on `MicroContextOptions` (created lazily per options instance), because the `ILoggerFactory` and the sensitive-data flag are per-options settings and DI may give different context registrations different factories. Connection details (connection string, data source, `DbConnection`, command timeout) also always come from the instance's own options, never from the cached provider.

A context **instance** holds only: a reference to the bundle, the options, the current transaction/connection state, and a concurrency guard. Creating one must be O(1) (CTX-3).

Connections (CTX-4, TX-1..TX-6):
- With no transaction, every operation opens its own connection (from `DbDataSource`, or a new pooled `SqlConnection`) and disposes it afterwards. That makes concurrent operations safe.
- With a `MicroTransaction` or `UseTransaction` active, every operation uses that connection. A second concurrent operation throws `InvalidOperationException("A second operation was started on this context instance while a transaction is active...")`.
- When the user supplies a `DbConnection`, EF Micro never disposes it. It opens the connection if it's closed and restores the previous state afterwards. If it is already open inside an ambient `TransactionScope`, it is enlisted explicitly (TX-5); connections opened inside a scope enlist on their own. `UseTransaction` rejects a transaction that belongs to a different configured connection.
- Multi-statement writes (`InsertRangeAsync`) are atomic as a whole (TX-1): an implicit transaction when none is active, a savepoint (`__EFMicroSavepoint`) inside the user's transaction (so a failure undoes only that write and the transaction stays usable, also on PostgreSQL), nothing extra inside an ambient `TransactionScope`. `MicroTransaction` exposes `CreateSavepointAsync`/`RollbackToSavepointAsync`/`ReleaseSavepointAsync` (TX-6). `DbTransaction.SupportsSavepoints` is not consulted: SqlClient reports `false` but implements savepoints.

## 6. Query pipeline (`Query/`, `Query/Sql/`)

1. **Parameter extraction.** `Skip`/`Take` counts (always constants in the tree, because `Queryable` wraps the int) become parameters named `__p_N`, as in EF Core, so paging reuses one plan; `First`/`Single` limits stay literals (`TOP(1)`, `LIMIT 2`). Enum conversions and nullable lifting stay outside extracted parameters, so an enum parameter gets the column's mapping and value converter. Walk the expression and replace every evaluatable subtree (closure field access, locals, method calls not depending on query roots or lambda parameters) with a `QueryParameterExpression(name, type)`, collecting the values. Constants written literally in the query stay constants. A constant holding a `MicroContext` (from filters built in `OnModelCreating`) is **rebound to the executing context instance** (FLT-3).
2. **Plan cache.** Key on the parameterized expression's structural shape (a custom `ExpressionEqualityComparer`) plus the options that affect translation (ignored filters, split, tags). A hit does no translation work (QRY-10). In front of it, a **shape cache** (`QueryShapeCache`) keys on the expression as the user built it: one read-only pass finds the subtrees step 1 would extract ("slots") and hashes everything else, captured values excluded. A hit compares the trees, evaluates the slots exactly as step 1 does and reuses the plan and parameter names, so a warm query neither rebuilds the tree nor hashes the parameterized one. A shape is cached only when a regular extraction took its values from exactly those slots (captured queries are cached only when they are a bare `MicroSet<T>`); cached trees hold no captured values.
3. **Preprocessing.** Normalize (inline `Queryable.Where` chains etc.), apply global query filters to every entity reference (top level, navigation joins, Include, subqueries) unless ignored, expand navigations into joins or subqueries, and collect Include trees.
4. **Translation** into the SQL syntax tree (`SelectExpression`) plus a **shaper**: an expression that builds results from a `DbDataReader` and is compiled to a delegate. Anything untranslatable throws `InvalidOperationException` with the expression text, the reason and a hint (QRY-8). Client evaluation is allowed only in the final projection.
5. **SQL generation.** The provider renders the tree to a string once per plan. Parameters that are collections (`Contains`) are rendered per execution: SQL Server expands them to `IN (@p0_0, …)`, padded to powers of two (and switches strategy when the 2,100-parameter limit is near); PostgreSQL uses `= ANY(@p)` with an array parameter.
6. **Execution and materialization.** Results are materialized with per-query identity resolution (REL-4), and Include collections are fixed up, including inverse navigations (REL-3).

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

Implemented additions to the SPI (all additive): `DatabaseProvider.Connection`, `CommandTimeout`, `MaxBatchSize`, `SqlExpressionFactory`, `RowVersionColumnName` (PostgreSQL: `xmin`), `ServiceCacheKey` (part of the `ContextServices` key) and `ValidateModel(IModel, ICollection<string>)` for provider-specific model errors. All SQL tree nodes, including `SelectExpression` and the commands, derive from `SqlExpression`, so `PostProcess(SqlExpression)` applies to whole statements. Extra nodes: `SqlFragmentExpression` (raw SQL such as `*`), `OrderingExpression`, `SqlCommandExpression` (base of the commands) and `ColumnValueSetter`. Visitors in provider assemblies use the protected `SqlExpressionVisitor.VisitChildren(SqlExpression)` helper. Provider SQL generators live in `src/*/Query/`, provider update SQL generators in `src/*/Update/`.

- **SQL Server:** brackets, `OFFSET … ROWS FETCH NEXT … ROWS ONLY` (and `TOP` when there is no offset), `OUTPUT INSERTED.*`, and a trigger-safe read-back (`OUTPUT INTO @t` table variable) when `HasTrigger` is configured (WRT-7). Batches insert several single-row `INSERT … OUTPUT` statements in one command so results stay in order.
- **PostgreSQL:** double quotes, `LIMIT/OFFSET`, `RETURNING`, the `xmin` system column as row version (`uint`), `ILIKE` via provider functions, arrays for `Contains`, and multi-statement batches through `NpgsqlBatch`.

### Writes (`Update/`)

- `UpdatePipeline` caches one `EntityWritePlans` per entity type: the single-row INSERT, batched INSERTs by row count, the UPDATE, the DELETE and partial UPDATEs by selected columns. All values are parameters (`@p0`, ...), so a warm write only reads the entity through the property accessors.
- `InsertRangeAsync` sends batches of single-row INSERT statements in one command (one result set per row, read in order), with as many rows as both `MaxBatchSize` and the parameter limit allow (`MaxParameterCount - 2`; sp_executesql's own parameters count on SQL Server). Generated values are written back only after the batch commits. Inserts store version counters as given.
- `UpdateAsync` writes every column except keys, store-generated columns and the concurrency token, and reads back `OnAddOrUpdate`/row version columns. Version counters render as `SET [Version] = @pN + 1 ... WHERE ... AND [Version] = @pN`; the entity is incremented after success. 0 affected rows → `MicroConcurrencyException` with one message for a missing row, a changed token and a row outside a write filter (FLT-5). Provider errors are wrapped in `MicroUpdateException` with the provider exception as `InnerException`.
- Partial updates (WRT-9) accept `e => e.A`, `e => new { e.A, e.B }`, tuples, complex properties (all their columns) and complex members (`e.Address.City`).
- SQL Server tables with `HasTrigger` (WRT-7): inserts and updates read back through `OUTPUT ... INTO @insertedN`/`@updatedN` table variables; updates without read-back and deletes append `SELECT @@ROWCOUNT;` (`UpdateSqlGenerator.SelectsRowCount`), because the ADO.NET rows-affected value includes rows changed by triggers. `DeleteCommand` carries `HasTriggers` for this.
- FLT-5 goes through `IWriteFilterTranslator` (`Update/IWriteFilterTranslator.cs`): `WriteFilter? Translate(IEntityType, string tableAlias, MicroContext)` returns the predicate (cached in the plan) and a `WriteFilter.AddParameterValues(MicroContext, IDictionary<string, object?>)` that evaluates the context-dependent parameters per execution. The current implementation reuses `ParameterExtractor` and `SqlTranslator`; it supports the entity's own columns, complex members, context members and captured values, and throws `NotSupportedException` for navigations. The predicate is post-processed by the provider (SQL Server search conditions) through a wrapping `SelectExpression`.

### Diagnostics (`Diagnostics/`)

- `CommandScope` wraps one command: `IMicroCommandInterceptor` hooks (DIA-4, registered with `AddInterceptors`), a client `Activity` that is current while the command runs, metrics and the SQL log. Writes use it. Callers that only call `MicroLogger.CommandExecuted/CommandError` (the query executor today) still get a span (created after the fact with the right start time and parent) and metrics, but not interceptors; the query executor should move to `CommandScope` to get interceptors and nested provider spans.
- `ActivitySource`/`Meter` are named `Rarugitu.EfMicro` (`MicroDiagnosticNames`). Instruments: `db.client.operation.duration` (s), `db.client.response.returned_rows`, `rarugitu.efmicro.command.affected_rows`, `rarugitu.efmicro.command.errors`. Tags: `db.system.name` (`microsoft.sql_server`, `postgresql`), `db.namespace`, `db.operation.name` (`INSERT`, `BATCH INSERT`, `UPDATE`, `DELETE`, `SELECT`), `db.collection.name`, `db.operation.batch.size`, `server.address`, `server.port`, `error.type`, `db.query.text` (always: the SQL is parameterized and never contains values; parameter values appear only in logs with `EnableSensitiveDataLogging()`).

## 8. Generated-code contract (`Internal/`, used by the generator)

```csharp
public static class GeneratedCodeRegistry                    // [EditorBrowsable(Never)]; thread-safe
{
    static void RegisterEntity<[DAM(Entity)] T>(GeneratedEntityInfo<T> info);   // called from [ModuleInitializer]
    static void RegisterContext<TContext>(GeneratedContextInfo<TContext> info) where TContext : MicroContext;
    static bool TryGetEntity<[DAM(Entity)] T>(out GeneratedEntityInfo<T>? info);
    static bool TryGetContext<TContext>(out GeneratedContextInfo<TContext>? info);
    // internal: FindEntity(Type) / FindContext(Type), used by the model builder
}
GeneratedEntityInfo<T>(members, createProperties, constructors = null, isComplete = true)
  (or GeneratedEntityInfo<T>(properties, constructors, isComplete) with the accessors created up front)
  - Members: GeneratedMember(name, nullability, canSet) per accessor, which is all the model builder reads. The
      accessors come from createProperties (a static method of the generated class), called once on first use, so
      start-up neither JIT-compiles nor instantiates the typed accessors of every type (cold start, PRD §9).
      Constructor factories are named static methods too, so registration loads no closure class.
  - Properties: GeneratedPropertyAccessor<TDeclaring, TProperty>(name, getter, setter, nullability, collection)
      setter: direct for accessible setters; [UnsafeAccessor] for private/protected/init setters and for the
      backing field of get-only auto properties (or an explicit _name/m_name field). Struct complex types use
      GeneratedStructPropertyAccessor (ref setter applied to the boxed value in place).
      nullability: NotNull/Nullable/Unknown from the declared annotations (NullabilityInfoContext is disabled
      in trimmed apps, so the core cannot read it at run time).
      collection: GeneratedCollectionFactory<TElement> for collection navigations: creates the declared shape
      (List, HashSet, Collection, ObservableCollection, array) and adds items without MakeGenericType.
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
      named in OnModelCreating). Classes the context applies itself (`ApplyConfiguration(new X())`) are skipped.
```

**Consumption.** `TypeBase.CreateAccessor` takes the generated accessor and otherwise falls back to `ReflectionPropertyAccessor`. Two more consumers work the same way: `ModelFinalizer.BindConstructors` (generated constructors, same selection rules) and nullability. `ContextServices` uses the generated set list and initializer, then applies the configurations. `NavigationCollections.Populate` is the Include fix-up helper: it fills or creates navigation collections through the generated factory. `TypeDiscovery.ResolveMapped` returns the `[DynamicallyAccessedMembers]`-annotated `Type` from the registry. That is why the generated path needs no trimming suppressions. Only the reflection fallback (`AssumeMappedWithoutGeneratedCode`) still carries one.

**Generator rules.** The generator is an incremental generator. It runs a syntax-only predicate on class declarations with a base list, and its models are equatable records that hold no symbols. Edits that don't touch a model therefore reuse the cached output. It generates nothing unless the compilation references EF Micro and some non-abstract, non-generic class derives from `MicroContext` (intermediate base classes included). Output is deterministic: `// <auto-generated/>`, `#nullable enable`, `global::` names only, `internal static` classes in `Rarugitu.EfMicro.Generated`, and one file per context and per reachable type. When a type isn't accessible from generated code (a private nested entity, a generic or abstract type), the generator emits no accessors for it. It emits a `[DynamicDependency]` preservation stub instead, so the reflection fallback still works when trimmed. Configuration classes that can't be applied automatically are reported as EFM1007 (see `docs/diagnostics.md`).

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
- **AOT:** `samples/Rarugitu.EfMicro.AotSample` publishes with `PublishAot=true` with **zero warnings**, and running it against PostgreSQL exercises every V1 feature (exit code 0 = pass).
  The sample's own query code suppresses the compiler-side IL2026/IL3050 warnings of anonymous-type and member-init projections and array literals, with justifications (`AotJustification` in `SampleRunner.cs`): those warnings come from the C# compiler's expression-tree factory calls, not from EF Micro. Applications see them too; the README's NativeAOT notes list the workarounds. The sample is PostgreSQL-only; SQL Server under NativeAOT works but `Microsoft.Data.SqlClient` brings its own trim warnings.

## 10. Ownership during parallel work

| Area | Folders |
|---|---|
| Foundation | everything in §1–§5, public facades, metadata, SPI skeletons |
| Query | `src/Rarugitu.EfMicro/Query/**`, `src/*/Query/**` in providers, query tests |
| Update, storage, diagnostics | `src/Rarugitu.EfMicro/{Update,Storage,Diagnostics}/**`, `src/*/Update/**` in providers, write/transaction tests |
| Generator and AOT | `src/Rarugitu.EfMicro.Generator/**`, `src/Rarugitu.EfMicro/Internal/**`, `samples/**`, generator tests |
| Spec tests | `tests/Rarugitu.EfMicro.IntegrationTests/Spec/**` (black-box, written from the PRD) |

Changes outside your area must be small and additive (for example, a new internal member). Mention them in your final report.
