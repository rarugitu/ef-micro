# Migrating from EF Core

EF Micro keeps EF Core's LINQ, mapping attributes and Fluent API, and drops the change tracker. Most query code ports by changing types and namespaces; write code needs the most changes, because there is no `SaveChanges`. This guide maps the API, lists what isn't supported, and points to the behavior differences. The reasons for each difference are in [PRD §11](PRD.md#11-behavioral-differences-from-ef-core); provider-specific translations are in [providers.md](providers.md).

## Before you start

- **Writes run immediately.** Each `InsertAsync`, `UpdateAsync` and `DeleteAsync` call is one statement (or one batch). There is no unit of work: wrap several writes in `BeginTransactionAsync` when they must succeed together.
- **`UpdateAsync` writes every column** of the entity you pass. Read the entity first, or use a partial update (`UpdateAsync(entity, e => new { e.Status })`) or `ExecuteUpdateAsync`. Add a concurrency token (`[Timestamp]`, or an `int`/`long` `[ConcurrencyCheck]` version counter) against lost updates.
- **The schema is yours.** There are no migrations and no `EnsureCreated`. Keep your EF Core migrations project, or move to SQL projects, DbUp or Flyway.
- **Writes are async-only.** Queries can still be enumerated synchronously.

## API mapping

### Context and registration

| EF Core | EF Micro |
|---|---|
| `DbContext` | `MicroContext` |
| `DbSet<T>` | `MicroSet<T>`, as an auto-property or `=> Set<T>()` |
| `DbContextOptions<TContext>` | `MicroContextOptions<TContext>`. With several contexts, each constructor must take its own `MicroContextOptions<TContext>`; options built for another context type are rejected. |
| `OnConfiguring(DbContextOptionsBuilder)` | `OnConfiguring(MicroContextOptionsBuilder)` |
| `OnModelCreating(ModelBuilder)`, `ConfigureConventions(ModelConfigurationBuilder)` | Same names, EF Micro's builder types. |
| `services.AddDbContext<T>(o => o.UseNpgsql(cs))` | `services.AddMicroContext<T>(o => o.UseNpgsql(cs))` |
| `AddDbContextFactory<T>()`, `IDbContextFactory<T>` | `AddMicroContextFactory<T>()`, `IMicroContextFactory<T>`. As in EF Core 10, it also registers `T`, created through the factory (scoped, or transient with a transient factory), unless `T` is already registered. |
| `AddDbContextPool<T>()` | Not needed: creating a context does no model work and allocates little (CTX-3). |
| `UseNpgsql(connectionString / NpgsqlDataSource / DbConnection)` | Same three forms. |
| `UseSqlServer(connectionString / DbConnection)` | Same. There is no `DbDataSource` overload: Microsoft.Data.SqlClient has no `DbDataSource` of its own (SqlClient pools connections by connection string), and EF Core's `UseSqlServer` has none either. |
| `UseSqlServer(…, o => o.CommandTimeout(30).MaxBatchSize(100))` | `o.CommandTimeout(30)`, `o.MaxBatchSize(100)`. There are no retrying execution strategies (`EnableRetryOnFailure`). |
| `EnableSensitiveDataLogging()`, `UseLoggerFactory(…)` | Same. |
| `AddInterceptors(DbCommandInterceptor)` | `AddInterceptors(IMicroCommandInterceptor)`: one interface for every command (queries, entity writes, `ExecuteUpdate`/`ExecuteDelete`). There are no connection, transaction or `SaveChanges` interceptors. |
| `UseSnakeCaseNamingConvention()` (EFCore.NamingConventions) | Built in: `UseSnakeCaseNamingConvention()`, `UseLowerCaseNamingConvention()`. |
| `UseQueryTrackingBehavior(NoTracking)` | Remove: there is no tracking. |

### Model building

| EF Core | EF Micro |
|---|---|
| DataAnnotations: `[Key]`, `[PrimaryKey]`, `[Keyless]`, `[Table]`, `[Column]`, `[NotMapped]`, `[Required]`, `[MaxLength]`, `[StringLength]`, `[Precision]`, `[Unicode]`, `[Timestamp]`, `[ConcurrencyCheck]`, `[DatabaseGenerated]`, `[ForeignKey]`, `[InverseProperty]`, `[ComplexType]` | Same attributes. |
| `modelBuilder.Entity<T>()` | Same. There is no non-generic `Entity(Type)`: it would need runtime generic instantiation, which isn't NativeAOT-safe. |
| `ToTable`, `ToView`, `HasKey`, `HasNoKey`, `Property`, `HasColumnName`, `HasColumnType`, `HasMaxLength`, `HasPrecision`, `IsUnicode`, `IsRequired`, `HasConversion`, `IsRowVersion`, `IsConcurrencyToken`, `ValueGeneratedNever/OnAdd/OnAddOrUpdate`, `ComplexProperty`, `HasOne`/`HasMany`/`WithOne`/`WithMany`, `HasForeignKey`, `HasPrincipalKey` (the primary key only), `HasQueryFilter`, `HasTrigger`, `HasDefaultSchema`, `Ignore` | Same names. |
| `OwnsOne` | `ComplexProperty`, or `[ComplexType]` on the class. `OwnsMany` has no equivalent: map a dependent entity type. |
| Schema-only configuration: `HasIndex`, `HasDefaultValue`, `HasDefaultValueSql`, `HasComputedColumnSql`, `HasCheckConstraint`, `HasComment`, `HasSequence`, `HasData`, `OnDelete` | Not available: EF Micro creates no schema. Keep it in the EF Core model that owns your migrations, and leave it out of the EF Micro model. Where it said that the database generates a value, say so with `ValueGeneratedOnAdd()` (defaults) or `ValueGeneratedOnAddOrUpdate()` (computed columns, and defaults of `Guid` properties, which `ValueGeneratedOnAdd()` generates on the client). |
| `ApplyConfiguration(new X())` | Same. Only a repeat of a class the generator already applied automatically to that entity type is skipped. |
| `ApplyConfigurationsFromAssembly(…)` | Remove it: the source generator applies the configuration classes for you (see [Configuration classes](#configuration-classes)). |
| `IModelCacheKeyFactory` | Not available: the model is built once per context type, provider and naming convention. |

### Querying

| EF Core | EF Micro |
|---|---|
| `using Microsoft.EntityFrameworkCore;` for the async operators | `using Rarugitu.EfMicro;` |
| `ToListAsync`, `ToArrayAsync`, `ToDictionaryAsync`, `AsAsyncEnumerable`, `ForEachAsync`, `First/FirstOrDefault/Single/SingleOrDefault/Last/LastOrDefaultAsync`, `Any/All/ContainsAsync`, `Count/LongCountAsync`, `Sum/Average/Min/MaxAsync` | Same names. |
| `Include`, `ThenInclude`, filtered Include, `AsSplitQuery`, `AsSingleQuery`, `TagWith`, `ToQueryString` | Same. |
| `IgnoreQueryFilters()`, `IgnoreQueryFilters(["SoftDelete"])` | Same, but always for the whole query, and unknown names throw ([README](../README.md#query-filters)). |
| `AsNoTracking()` | Available as a no-op, so existing code compiles. Results are never tracked. |
| `AsNoTrackingWithIdentityResolution()`, `AsTracking()` | Not available; remove them. Identity is always resolved within each query (as with `AsNoTrackingWithIdentityResolution`), and no query can track. |
| `Find`/`FindAsync` | `FindAsync` only; it always queries the database. `FindAsync(null)` and a null key part throw. |
| `EF.Functions.Like` | `MicroFunctions.Like` |
| Other `EF.Functions`, `EF.Property` | Not available (provider functions are planned, PRV-4). |
| `FromSql`, `FromSqlRaw`, `SqlQuery`, `ExecuteSql` | Planned for V2. Until then, run SQL through Dapper or ADO.NET on the same connection and transaction (`UseTransaction`). |
| `EF.CompileQuery`, `EF.CompileAsyncQuery`, compiled models | Not available. Query plans are cached by shape; build-time precompilation is planned. |
| Non-generic `IQueryProvider.CreateQuery(Expression)` and `Execute(Expression)` | They throw `NotSupportedException` (runtime generic instantiation isn't NativeAOT-safe). Use `CreateQuery<TElement>(Expression)`, `Execute<TResult>(Expression)` or the generic `Queryable` operators. Dynamic LINQ libraries that build queries with the non-generic calls are not supported. |
| A query that combines queryables of two context instances | Throws `InvalidOperationException` before any SQL is sent, as in EF Core. |

The list of translated members and operators per provider is in [providers.md](providers.md). Anything that can't be translated is an error, also in the final `Select` (see [Behavior differences](#behavior-differences)).

### Writes

| EF Core | EF Micro |
|---|---|
| `Add(e)` + `SaveChangesAsync()` | `InsertAsync(e)`: generated keys, defaults and row versions are written back to `e`. |
| `AddRange(list)` + `SaveChangesAsync()` | `InsertRangeAsync(list)`: batched and atomic (all rows or none). |
| Change properties of a tracked entity + `SaveChangesAsync()` | `UpdateAsync(e)` (all columns) or `UpdateAsync(e, e => new { e.Status, e.Total })` (listed columns). |
| `Remove(e)` + `SaveChangesAsync()` | `DeleteAsync(e)`; the key (and the concurrency token, if any) must be set. |
| `ExecuteUpdateAsync`, `ExecuteDeleteAsync` | Same. They also increment version counters and return the rows the statement changed ([PRD §11](PRD.md#writes)). |
| `DbUpdateConcurrencyException` | `MicroConcurrencyException` (`EntityType`, `KeyValues`) |
| `DbUpdateException` | `MicroUpdateException` (`EntityType`, `KeyValues`, `EntityIndex` for range inserts), also for `ExecuteUpdate`/`ExecuteDelete` |
| Graph saves (adding an order with its lines) | Insert each entity yourself, principal first, and set the foreign keys. |

### Transactions

| EF Core | EF Micro |
|---|---|
| `db.Database.BeginTransactionAsync(ct)` | `db.BeginTransactionAsync(ct)`, or `db.BeginTransactionAsync(IsolationLevel.Serializable, ct)` |
| `db.Database.UseTransaction(tx)` | `db.UseTransaction(tx)`; `CurrentTransaction` then wraps `tx` without owning it. |
| `db.Database.CurrentTransaction` | `db.CurrentTransaction` |
| `CommitAsync`, `RollbackAsync`, `CreateSavepointAsync`, `RollbackToSavepointAsync`, `ReleaseSavepointAsync` | Same. Savepoint names should be plain identifiers that are not SQL keywords. |
| `TransactionScope` | Supported, with `TransactionScopeAsyncFlowOption.Enabled`. `BeginTransactionAsync` inside a scope throws, as in EF Core. Writes in a scope get savepoints where they need them (every write on PostgreSQL, `InsertRangeAsync` on SQL Server), and a failed command that aborts the transaction makes completing the scope throw `TransactionAbortedException` (PRD TX-5). |
| `db.Database.GetDbConnection()` | Not available. To share a connection with Dapper or ADO.NET, create it yourself and pass it to `UseNpgsql`/`UseSqlServer`, then call `UseTransaction`. |

## Not supported

Left out by design (PRD §3):

- Change tracking, `SaveChanges`, lazy and explicit loading, graph writes, client-side cascade delete.
- Migrations, `EnsureCreated`, scaffolding.
- Shadow properties and shadow foreign keys: every relationship needs a foreign key property.
- Many-to-many skip navigations: map the join entity.
- Inheritance mapping (TPH, TPT, TPC), owned collections, JSON columns, spatial types, temporal tables, full-text and vector search.
- Concurrency tokens other than database-generated tokens and `int`/`long` version counters (EFM1003).
- Synchronous writes.
- SQLite, MySQL, Cosmos and in-memory providers.

Not available now:

- Alternate keys: there is no `HasAlternateKey`, and `HasPrincipalKey` that names anything but the primary key is a model error. Join on the columns in the query instead.
- Raw SQL (V2), provider-specific functions (PRV-4), precompiled queries.
- The non-generic `ModelBuilder.Entity(Type)` and `IQueryProvider.CreateQuery`/`Execute` (not NativeAOT-safe), schema-only builder APIs (no schema creation), a `DbDataSource` overload for SQL Server (SqlClient has none), `AsTracking()`. Remove the calls when porting.

## Behavior differences

[PRD §11](PRD.md#11-behavioral-differences-from-ef-core) lists every difference with its reason. The ones most likely to matter when porting:

- **Store-generated keys are never sent.** An `int`/`long`/`short` key is identity-generated by convention, and an explicit value you set is overwritten by the database's. To insert your own keys, use `ValueGeneratedNever()` or `[DatabaseGenerated(DatabaseGeneratedOption.None)]`.
- **Each entity write in a transaction gets its own savepoint**, so a failed write doesn't break the transaction (also on PostgreSQL). On PostgreSQL, committing a transaction in which a command failed throws instead of silently rolling back.
- **Query filters** are rebound to each context instance wherever the filter reaches the context (closures, configuration classes); a filter that reaches it through another object's method is a model error. A query captured in a filter (`allowed.Contains(o.TenantId)`) becomes a subquery run with the executing context's values; declare it `IQueryable<T>`. `IgnoreQueryFilters` applies to the whole query. Inserts are never filtered.
- **Client evaluation is off.** EF Core runs a method call, an interpolated string or a computed property in the final `Select` on the client without saying so. EF Micro reports it as a build error ([EFM1012](diagnostics.md#efm1012)) and throws at run time, unless the query calls `AllowClientEvaluation()`. While porting, `<EfMicroAllowClientEvaluation>true</EfMicroAllowClientEvaluation>` in the project turns the errors into warnings.
- **Members of positional records can be read in SQL.** EF Core rejects `Select(o => new Row(o.Id, o.Name)).Where(r => r.Name == …)`; EF Micro translates it when `Row` is a positional record. For any other class with a constructor it is an error too.
- **Constants are parameters.** String, date, `Guid` and `decimal` constants written in a query are sent as parameters; numbers, booleans, enums and `null` stay in the SQL. `DateTime.Now`/`UtcNow` are evaluated by the application, once per query.
- **Enums stored as text** can't be ordered or compared with `<`/`>`.
- **`bool` stored as text** uses `"true"`/`"false"`, not EF Core's `"1"`/`"0"`. Use `HasConversion(new BoolToStringConverter("0", "1"))` for existing data.
- **PostgreSQL `DateTime`**: `timestamp with time zone` takes `Utc` values (`Local` is converted, `Unspecified` throws); `timestamp without time zone` rejects `Utc` ([providers.md](providers.md#postgresql-datetime-rules)).
- **The model is built once**, from the first context instance. Instance values read in `OnModelCreating` are the first instance's. In a query filter, only values read through the context (`_tenant.Id` with `_tenant` a field of the context) are read per instance; a value captured in another way (a local variable, a constructor argument of a configuration class) would stay the first instance's, as in EF Core, so it is an error ([EFM1014](diagnostics.md#efm1014)). Allow a value that every context shares with `MicroFilter.Shared(value)` ([README](../README.md#query-filters)).
- **Concurrent operations** on one context are allowed outside a transaction (each uses its own pooled connection) and throw inside one.
- **Diagnostics:** the query log line gives the execution time like EF Core's, plus the rows read and the total time; single-table query spans are named `SELECT <table>`; `error.type` is the database's error code. Event IDs, metrics and the query cache warning are in [diagnostics.md](diagnostics.md#log-events).

## Configuration classes

`ApplyConfigurationsFromAssembly` scans the assembly at run time, which NativeAOT can't do. EF Micro's source generator applies the `IEntityTypeConfiguration<T>` classes of the context's project instead, per context and per entity type the context reaches, before `OnModelCreating`:

- Classes with a constructor that takes parameters are never applied automatically: apply them yourself (`modelBuilder.ApplyConfiguration(new OrderConfig(this))`).
- When a context applies a configuration class to an entity type itself, no class is applied automatically to that entity type in that context. A base context's `OnModelCreating` counts only when the overrides call `base.OnModelCreating`.
- Classes are applied in ordinal order of their full names; `OnModelCreating` runs last and wins.
- Classes in other projects, and classes the generator can't create (abstract, generic, private, `file`-local, or without a parameterless constructor), are not applied automatically either. Analyzer EFM1007 reports the ones your project doesn't apply. A generic context whose sets use a type parameter gets EFM1011. A context derived from a context in another project doesn't get the classes, or the query filters, applied to its base context; that is a build error ([EFM1013](diagnostics.md#efm1013)).

Details: [diagnostics.md](diagnostics.md#efm1007).

## NativeAOT

EF Micro's mapping is source-generated, so an app publishes with `PublishAot` without EF Micro-specific setup. Points to check when porting:

- Anonymous-type and object-initializer projections and array literals in queries give compiler-side IL2026/IL3050 warnings; projections into a positional record (`new Row(o.Id, o.Name)`) and captured arrays avoid them ([README](../README.md#nativeaot-notes)).
- The generator registers the value types that query expressions in your code project into collections (`Select(o => o.Lines.Select(l => l.Status).ToList())` or `.ToArray()` with an enum `Status`). A query expression built at run time with `Expression` APIs or a dynamic LINQ library isn't seen: for a collection of an enum or of your own struct in such a query, call `GeneratedCodeRegistry.RegisterCollectionElement<T>()` at startup. Common value types (`int`, `long`, `decimal`, `Guid`, `DateTime`, `DateOnly`, …, and their nullable forms) always work. Element types nested in a generic type or marked `[Obsolete(error: true)]` are never registered by the generator: project them into a class.
- Types the generator can't name (private nested, `file`-local, `[Obsolete(error: true)]`) are mapped by reflection (EFM1009).
- With SQL Server, `Microsoft.Data.SqlClient` has its own trim warnings (IL2104/IL3053; exempt them if you build with warnings as errors) and doesn't support `InvariantGlobalization`. CI runs the AOT sample against SQL Server; still test your app's AOT build.

## Entities in another project

When the entity types live in a domain project and the context in another, the context's project can see only the entities' public and protected members. EF Micro generates accessors for those and uses reflection for the rest (constructors, private setters, backing fields); analyzer EFM1010 reports such types. This works under the JIT. For complete generated code (trimming, NativeAOT), reference `Rarugitu.EfMicro` in the domain project and declare a context there that reaches the entity types: a package reference alone generates nothing.
