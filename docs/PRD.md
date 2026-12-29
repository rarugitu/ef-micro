# EF Micro (Entity Framework Micro): Product Requirements Document (V1)

| | |
|---|---|
| Status | Draft 0.3: requirements, with the implementation status below |
| Date | 2026-12-16 |
| Owner | rarugitu |
| License | MIT |
| NuGet packages | `Rarugitu.EfMicro`, `Rarugitu.EfMicro.SqlServer`, `Rarugitu.EfMicro.PostgreSql` |
| Root namespace | `Rarugitu.EfMicro` |
| Baseline analysed | EF Core 10 (LTS) |

---

## 1. Summary

EF Micro (Entity Framework Micro) is a lightweight .NET data-access library. It is an independent project, not affiliated with Microsoft or the Entity Framework team. You write LINQ against plain C# classes, and EF Micro translates it to SQL and maps rows to objects and objects to rows, the way EF Core does. It has **no change tracking and no migrations**. Every call you make runs right away as a SQL statement you can predict.

In one line: **EF Core's developer experience at Dapper's speed, without SQL strings, Native AOT-ready.**

Most of EF Core's weight comes from two subsystems: the change tracker and migrations. Removing them also removes a long tail of features that exist only to support them:

- `ValueComparer`, snapshots, `Attach`/`Entry`/entity states, and the cross-query identity map serve only the tracker.
- Indexes, check constraints, `HasDefaultValueSql`, seed data, comments and the model snapshot serve only migrations.
- Context pooling exists only because a context is expensive to create. An EF Micro context is not.

What's left is the part developers actually want: LINQ translation, mapping, and set-based writes.

### Implementation status

As of 2026-12-16, version `10.0.0-alpha` is on nuget.org. This document describes requirements: where the implementation differs, it is marked in place and summarized here.

**"1.0" in this document means the first stable release.** Versions follow the target .NET major ([RELEASING.md](RELEASING.md)), so that release is `10.0.0`.

| Area | Status |
|---|---|
| §8 functional requirements | Every **Must** item is implemented and has tests on both providers. **PRV-4** (provider-specific functions such as `ILIKE`, Could) is not implemented: only `MicroFunctions.Like` exists. **DIA-3** (analyzers, Should) is partial: model errors and multiple collection Includes are reported, but not precompilation status or untranslatable expressions. |
| §9 performance | Measured in [benchmarks.md](benchmarks.md). Query by key, 100-row list, Count and DTO projection meet the "≤ EF Core NoTracking" target. The insert, context-creation and package-size targets are met too. Cold start has no ratio target any more (the 5× target was unreachable): EF Micro is about 4.2× faster than EF Core 10 without a compiled model, about 5.3× with ReadyToRun. The other numbers were re-run after the review fixes (`bc6e657`). The **precompiled-query target can't be measured**, because precompilation isn't built. Benchmarks run manually, **not in CI**. |
| §9 NativeAOT | The library has zero trim/AOT warnings, and the NativeAOT sample passes on PostgreSQL and SQL Server in CI. Applications can still get warnings from anonymous-type, object-initializer and array-literal query expressions, and from the SQL Server client; see the README's [NativeAOT notes](https://github.com/rarugitu/ef-micro#nativeaot-notes). |
| §9 quality | Provider tests run against real databases in CI. EF Core's Northwind query tests are ported (`tests/Rarugitu.EfMicro.NorthwindTests`): 96% of the in-scope cases pass on PostgreSQL and on SQL Server. |
| §10 architecture | Source-generated metadata, property accessors and constructor factories: done, with a reflection fallback for types the generator can't name or see. Query shapers are compiled with `Expression.Compile` under the JIT and interpreted under NativeAOT. **Build-time query precompilation with interceptors is not implemented**: every query goes through the runtime translator and its plan cache ([ARCHITECTURE.md](ARCHITECTURE.md) §8 has the design note). |
| Deliberate deviations | `MicroSet<T>` doesn't implement `IAsyncEnumerable<T>` (QRY-1). Database error text, and key values in exception messages, appear only with sensitive data logging. The other differences from EF Core are listed in §11. |

## 2. Problem

A .NET developer who doesn't want SQL in their code has two options today, and both cost something:

| Option | What you pay |
|---|---|
| **EF Core** | A stateful change tracker: memory use, "entity is already being tracked" errors, and surprises in long-lived contexts. `SaveChanges` hides when and which SQL runs. You get a migrations/model-building pipeline whether you need it or not, startup is costly because the model is built on first use, and NativeAOT support is still experimental with extra tooling steps (compiled model + precompiled queries). |
| **Dapper** | SQL strings in C#. The compiler doesn't check them, refactoring breaks them silently, and the SQL is tied to one database dialect. |
| **linq2db** | Close to the goal (LINQ, no tracking, fast), but its API and mental model are its own, so it's unfamiliar to the large majority of .NET developers who learned EF. |

Many teams already use EF Core as "LINQ-to-SQL with `AsNoTracking()` everywhere" and fight the rest of it. EF Micro is built for them.

## 3. Goals and non-goals

### Goals

| # | Goal |
|---|---|
| G1 | **EF familiarity.** An EF Core developer is productive in minutes: same concepts, method names, attributes and configuration style. |
| G2 | **No SQL in .NET code (V1).** Queries, writes and configuration are all expressed in C#. |
| G3 | **Speed and footprint.** Dapper-class query speed and allocations, near-zero startup cost, small package size. |
| G4 | **Native AOT and trimming, first-class.** Every V1 feature works under NativeAOT, and EF Micro itself produces zero trim/AOT warnings. Warnings that come from the application's own query expressions or from an ADO.NET provider are documented with workarounds (README, NativeAOT notes). |
| G5 | **Predictability.** No hidden state; each call maps to a known SQL statement; untranslatable LINQ fails loudly. |
| G6 | **Fits into modern .NET.** DI, `ILogger`, configuration, OpenTelemetry, nullable reference types, async/cancellation throughout. |

### Non-goals (V1)

- Change tracking, `SaveChanges`/unit of work, an identity map shared across queries.
- Migrations, schema creation (`EnsureCreated`), scaffolding (DB → classes). The schema is managed outside EF Micro (SQL projects, DbUp, Flyway, DBAs).
- Raw SQL (`FromSql`, `SqlQuery`, `ExecuteSql`) and stored procedures, planned for **V2**.
- Lazy loading, explicit loading, graph writes, client-side cascade delete.
- Many-to-many skip navigations (implicit join table). Use an explicit join entity instead.
- Inheritance mapping (TPH/TPT/TPC), JSON columns, spatial, temporal tables, full-text and vector search.
- Upsert and bulk insert (backlog, no commitment).
- Synchronous write APIs. Writes are async-only; queries can still be enumerated synchronously.
- SQLite, MySQL/MariaDB, Cosmos and in-memory providers.
- Being a drop-in replacement for EF Core or sharing its types.

## 4. Target users

1. **The EF-without-tracking developer.** Builds APIs and microservices, already uses `AsNoTracking()` everywhere, and writes with `ExecuteUpdate` or small inserts. Wants EF's LINQ without the rest.
2. **The Dapper developer tired of SQL strings.** Wants compile-time-checked queries and refactoring safety while keeping Dapper's speed.
3. **The cloud-native / serverless developer.** Needs NativeAOT, small images and fast cold starts (Functions, Lambda, containers that scale to zero).
4. **Database-first teams.** The schema belongs to DBAs or a SQL project; they want mapping, not migrations.

## 5. Positioning

| | EF Core 10 | Dapper | linq2db | **EF Micro** |
|---|---|---|---|---|
| Queries written in | LINQ | SQL strings | LINQ | **LINQ** |
| Change tracking | Yes (opt-out) | No | No | **No** |
| Migrations | Yes | No | No | **No** |
| API familiar to EF users | — | No | No | **Yes** |
| Writes | `SaveChanges` | SQL | Explicit | **Explicit, immediate** |
| Native AOT | Experimental | Via Dapper.AOT | Partial | **First-class (source-generated)** |
| Startup cost | Model build + query compile | ~None | Mapping build | **Low (generated model; each query shape translated once)** |

## 6. Product principles

1. **What you call is what runs.** Each awaited data call maps to one predictable SQL statement, or to a documented fixed set (for example, a split query).
2. **Fail at translation, never silently.** LINQ that can't be translated throws, naming the failing expression. Code runs on the client only in the final projection, only where the application allows it, and with a warning (QRY-8).
3. **EF where it fits, different where tracking leaked in.** Keep EF's names and concepts. Change them only where EF's behavior depends on the tracker.
4. **AOT by construction.** Generated code instead of reflection wherever the generator can see the types (reflection is only a fallback): no runtime assembly scanning, no dynamic proxies, no IL emitted by EF Micro itself.
5. **Pay only for what you use.** An unconfigured feature (filters, converters, concurrency tokens) adds no runtime work.

## 7. Developer experience walkthrough

### Entities: plain classes or records with standard DataAnnotations

```csharp
public class Customer
{
    public int Id { get; set; }                           // key by convention, IDENTITY
    [MaxLength(200)] public required string Name { get; set; }
    public required Address Address { get; set; }         // complex type → Address_Street, Address_City, ...
    public List<Order> Orders { get; set; } = [];
}

public class Order
{
    public int Id { get; set; }
    public int CustomerId { get; set; }                   // explicit FK (required in V1)
    public Customer Customer { get; set; } = null!;
    public OrderStatus Status { get; set; }               // stored as string, see OnModelCreating
    public decimal Total { get; set; }
    public bool IsDeleted { get; set; }
    [Timestamp] public byte[] RowVersion { get; set; } = [];  // SQL Server rowversion; PostgreSQL: [Timestamp] public uint RowVersion (xmin)
    public List<OrderLine> Lines { get; set; } = [];
}

public class OrderLine
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public required string Sku { get; set; }
    public int Quantity { get; set; }
}

[ComplexType]
public record Address(string Street, string City, string Country);
```

### Context and registration

```csharp
using Rarugitu.EfMicro;

public sealed class ShopDb(MicroContextOptions<ShopDb> options) : MicroContext(options)
{
    public MicroSet<Customer> Customers => Set<Customer>();
    public MicroSet<Order> Orders => Set<Order>();
    public MicroSet<OrderLine> OrderLines => Set<OrderLine>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Order>(order =>
        {
            order.Property(o => o.Status).HasConversion<string>();
            order.HasQueryFilter("SoftDelete", o => !o.IsDeleted);
        });
    }
}

// Program.cs
builder.Services.AddMicroContext<ShopDb>(options => options
    .UseSqlServer(builder.Configuration.GetConnectionString("Shop")!));

// PostgreSQL (row versions are the xmin system column: declare RowVersion as uint, see above):
// options.UseNpgsql(dataSource).UseSnakeCaseNamingConvention();
```

### Reading

```csharp
// One SQL statement; the soft-delete filter is applied automatically.
var recent = await db.Orders
    .Where(o => o.Customer.Address.Country == "PL" && o.Total > 100m)
    .Include(o => o.Lines)
    .OrderByDescending(o => o.Id)
    .Take(20)
    .ToListAsync(ct);

var summaries = await db.Customers
    .Where(c => c.Orders.Any())
    .Select(c => new CustomerSummary(c.Id, c.Name, c.Orders.Count(), c.Orders.Sum(o => o.Total)))
    .ToListAsync(ct);

var customer = await db.Customers.FindAsync(42, ct);   // always queries the database
```

### Writing: every call executes immediately

```csharp
var order = new Order { CustomerId = 42, Total = 99.90m };
await db.Orders.InsertAsync(order, ct);                 // order.Id and order.RowVersion filled from the DB

foreach (var line in lines) line.OrderId = order.Id;    // writes are shallow: you set the FKs
await db.OrderLines.InsertRangeAsync(lines, ct);        // batched

order.Status = OrderStatus.Paid;
await db.Orders.UpdateAsync(order, ct);                 // all columns, WHERE Id = @id AND RowVersion = @rv

await db.Orders
    .Where(o => o.Status == OrderStatus.Cancelled)
    .ExecuteUpdateAsync(s => s.SetProperty(o => o.IsDeleted, true), ct);

await db.Orders
    .IgnoreQueryFilters(["SoftDelete"])                 // filters apply to bulk ops too, so lift it to purge
    .Where(o => o.IsDeleted)
    .ExecuteDeleteAsync(ct);
```

### Transactions

```csharp
await using var tx = await db.BeginTransactionAsync(ct);
await db.Orders.InsertAsync(order, ct);
await db.OrderLines.InsertRangeAsync(lines, ct);
await tx.CommitAsync(ct);                               // dispose without commit = rollback
```

## 8. Functional requirements

Priority: **Must** (ships in 1.0), **Should** (planned for 1.0, can slip to 1.x), **Could** (only if it's cheap).

### 8.1 Context, configuration and DI (CTX)

| ID | Requirement | Priority |
|---|---|---|
| CTX-1 | A `MicroContext` base class. A user context exposes one `MicroSet<T>` per entity, either as `=> Set<T>()` or as an auto-property that the source generator wires up. | Must |
| CTX-2 | `services.AddMicroContext<TContext>(o => …)` registers the context (scoped by default), with options and model as singletons. `OnConfiguring` and manual construction without DI also work. With several contexts, each context's constructor takes `MicroContextOptions<TContext>`: options built for another context type are rejected by the `MicroContext` constructor, as in EF Core. | Must |
| CTX-3 | Creating a context instance costs O(1): no model building, no connection opened, no per-instance caches. The model is built once per context type and process. | Must |
| CTX-4 | Outside an explicit transaction, one context instance can run concurrent operations, each on its own pooled connection. (This throws in EF Core.) | Must |
| CTX-5 | Provider configuration accepts a connection string, a `DbDataSource` where the ADO.NET provider has one (PostgreSQL: `NpgsqlDataSource`), or an existing `DbConnection`. SQL Server takes a connection string (pooled by SqlClient) or a `DbConnection`: Microsoft.Data.SqlClient has no `DbDataSource` of its own, and EF Core's `UseSqlServer` has no such overload either. | Must |
| CTX-6 | `IMicroContextFactory<TContext>` for code without a DI scope (background services, Blazor Server). `AddMicroContextFactory<TContext>()` also registers `TContext`, created through the factory (scoped, or transient with a transient factory), unless it is already registered, as EF Core 10's `AddDbContextFactory` does. | Could |

### 8.2 Model and mapping (MAP)

| ID | Requirement | Priority |
|---|---|---|
| MAP-1 | Conventions as in EF: `Id`/`<Type>Id` is the key, the table name comes from the set property (or the type name), the column name equals the property name, and FKs are discovered from `<Navigation>Id`. | Must |
| MAP-2 | BCL DataAnnotations work as-is: `[Key]`, `[Table]`, `[Column]`, `[NotMapped]` (on a property, or on a class, which excludes the type unless it is configured with `Entity<T>()`), `[DatabaseGenerated]`, `[ForeignKey]`, `[InverseProperty]`, `[Timestamp]`, `[ConcurrencyCheck]`, `[ComplexType]` (classes and records; the BCL attribute can't be put on structs, so structs use `ComplexProperty`), `[MaxLength]`, `[Required]`. The EF-only attributes that are needed (`[PrimaryKey]`, `[Keyless]`, `[Precision]`) get EF Micro equivalents with the same names. | Must |
| MAP-3 | Fluent API in `OnModelCreating(ModelBuilder)` and `IEntityTypeConfiguration<T>`, using EF's method names for the in-scope subset: `ToTable`, `ToView`, `HasKey`, `HasNoKey`, `Property`, `HasColumnName`, `HasConversion`, `HasOne/WithMany/HasForeignKey`, `ComplexProperty`, `HasQueryFilter`, `IsRowVersion`, `IsConcurrencyToken`, `Ignore`. The generator discovers configuration classes, so there is no assembly scanning. Rule: for each context and each entity type it reaches, the configuration classes for that type declared in the context's assembly that have no constructor with parameters are applied before `OnModelCreating` (in ordinal order of their full names, so the last one wins a conflict, and `OnModelCreating` wins over all of them), **unless the context applies a configuration class for that entity type itself**; then none is applied automatically for that type in that context. A base context's `OnModelCreating` counts only when every override below it calls `base.OnModelCreating`. A class with a constructor that takes parameters is the application's to create and is never applied automatically. An `ApplyConfiguration` call of a class the generator already applied to that entity type for the context does nothing; every other call runs, as in EF Core. Generic contexts get the classes for the types they name; for sets bound to a type parameter the generator reports EFM1011. A context derived in another assembly does not get the classes applied to its base context, query filters included, which is a build error (EFM1013). See [diagnostics.md](diagnostics.md#efm1007). | Must |
| MAP-4 | Naming conventions built in: as-is (default), snake_case, lowercase, configurable per context. snake_case is the norm on PostgreSQL; EF needs a third-party package for it. | Must |
| MAP-5 | Entity shapes: classes and records, parameterless or parameterized constructors (constructor binding), `init` and `required` members, nullable reference and value types. Properties without a setter, a backing field or a constructor parameter of the same name (computed properties such as `FullName => First + " " + Last`) are not mapped, as in EF Core. A constructor parameter must accept every value of its property: a nullable property needs a nullable parameter. | Must |
| MAP-6 | Non-public setters, init-only properties and backing fields are set through generated `[UnsafeAccessor]`s, also when declared on a base class (generic or not; generic base classes through a generic accessor class). A backing field can have a more specific type than its property (`List<string> _tags` for `IReadOnlyList<string> Tags`); it is set by reflection. An override that redeclares only the getter uses the inherited setter. Members the generator can't see (private members of base classes in other assemblies, types it can't name: EFM1009, EFM1010) are set by reflection. | Should |
| MAP-7 | Composite primary keys. | Must |
| MAP-8 | Keyless entities mapped to tables or views. They are read-only: entity writes and `ExecuteUpdateAsync`/`ExecuteDeleteAsync` throw. | Should |
| MAP-9 | Type mapping: integral and floating types, `decimal` (configurable precision/scale; default `decimal(18,2)` on SQL Server and `numeric` on PostgreSQL), `bool`, `string` (length, unicode), `char`, `Guid`, `byte[]`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, and enums (as the underlying number by default), plus nullable versions of all of these. Types without a native column type (`sbyte`, `ushort`, `uint`, `ulong`, `char`, PostgreSQL `byte`) are stored through a wider type and are queryable like the others. `HasColumnType`/`[Column(TypeName)]` selects the mapping and the parameter type; its facets override `HasMaxLength`/`HasPrecision`. Parameters never lose digits: SQL Server decimal parameters are widened to the value's scale. Per-provider tables, the PostgreSQL `DateTime` rules and the SQL Server `time` range: [providers.md](providers.md#store-types). | Must |
| MAP-10 | Key generation: database identity values are read back. Client-generated `Guid` keys are generated by the provider so they sort in insertion order in the database: version 7 (`Guid.CreateVersion7()`) on PostgreSQL; on SQL Server, which compares `uniqueidentifier` by its last bytes first, Guids with an increasing counter in those bytes (as EF Core's SQL Server provider generates them), or version 7 with `UseSqlServer(…, o => o.UseVersion7GuidKeys())`. A single `int`/`long`/`short` key that is not an FK is generated by the database by convention, like `[DatabaseGenerated(Identity)]`/`ValueGeneratedOnAdd()`: its value is never sent, even when the entity holds one. To insert explicit keys, use `[DatabaseGenerated(DatabaseGeneratedOption.None)]` or `ValueGeneratedNever()`. | Must |
| MAP-11 | The model is validated on first use, with actionable errors (missing key, unsupported concurrency token, unmapped type, missing FK property, invalid facets and names, recursive or abstract types, write filters that use navigations). | Must |

### 8.3 Querying (QRY)

| ID | Requirement | Priority |
|---|---|---|
| QRY-1 | `MicroSet<T>` implements `IQueryable<T>`; `await foreach` works through `AsAsyncEnumerable()`. (`MicroSet<T>` deliberately does not implement `IAsyncEnumerable<T>`: with .NET 10's built-in async LINQ that makes every `Where`/`Select` call ambiguous.) A LINQ query becomes one parameterized SQL statement. | Must |
| QRY-2 | Operators: `Where`; `Select` (entity, scalar, anonymous type, DTO/record constructor, member init); `OrderBy/ThenBy` and their `Descending` forms; `Skip`, `Take`, `First(OrDefault)`, `Single(OrDefault)`, `Any`, `All`, `Count`, `LongCount`, `Sum`, `Min`, `Max`, `Average`, `Distinct`; `Contains` (including local collections); `Join`; `GroupJoin` + `SelectMany` + `DefaultIfEmpty` and .NET 10 `LeftJoin`/`RightJoin`; `GroupBy` with an aggregate projection; `?:` and `??`. *Under NativeAOT, anonymous-type and member-init projections and array literals produce compiler-side trim/AOT warnings in the application (they run correctly); constructor projections and captured arrays don't. See the README's NativeAOT notes.* | Must |
| QRY-3 | `Union`, `Concat`, `Intersect`, `Except`; collection projections inside `Select` (`Lines = o.Lines.Select(...).ToList()`, also `ToHashSet()` and `ToArray()`; an array is filled as a list and copied once the result's collections are complete, QRY-8). | Should |
| QRY-4 | Member and method translation: string (`Contains`, `StartsWith`, `EndsWith`, `ToUpper/ToLower`, `Trim`, `Length`, `Substring`, `IndexOf`, `Replace`, `IsNullOrEmpty/IsNullOrWhiteSpace`, `Compare`), `Math` (`Abs`, `Round`, `Floor`, `Ceiling`, `Max`, `Min`), date/time members, `Add*` and `TimeSpan.Total*`, `Enum.HasFlag`, `MicroFunctions.Like`. The full list is documented per provider in [providers.md](providers.md). | Must |
| QRY-5 | Async terminal operators with EF's names and a `CancellationToken` (a cancelled query or write throws `OperationCanceledException`, whatever the driver throws; an error with a cause of its own, such as a violated constraint or a timeout, stays that error when the token is cancelled too): `ToListAsync`, `ToArrayAsync`, `ToDictionaryAsync`, `First(OrDefault)Async`, `Single(OrDefault)Async`, `AnyAsync`, `AllAsync`, `CountAsync`, `LongCountAsync`, `SumAsync`, `MinAsync`, `MaxAsync`, `AverageAsync`. Results can stream through `await foreach`/`AsAsyncEnumerable`, and sync LINQ enumeration works too. | Must |
| QRY-6 | `FindAsync(key)` looks up by primary key and always queries the database (there is no cache to check). | Must |
| QRY-7 | C# null semantics: `==`/`!=` between nullable operands behave like C#, not like SQL three-valued logic. | Must |
| QRY-8 | Untranslatable expressions throw an exception with the failing sub-expression, the reason and a hint. Client evaluation is off by default: code in the final projection that has no translation is a build error where an analyzer can see it (EFM1012, DIA-3), and throws at run time before any SQL is sent. It can be allowed for one query (`AllowClientEvaluation()`), for a context (`MicroContextOptionsBuilder.AllowClientEvaluation()`) or for a project (the MSBuild property `EfMicroAllowClientEvaluation`, which makes EFM1012 a warning). Allowed client code logs a warning with the code and the number of rows it ran for (event 20500). What only gives the result its shape (constructors, initializers, tuples, `?:`, `??`, casts, `ToList()`) is not client evaluation, and neither is code that does not depend on a row, which is evaluated once, before the query (QRY-9). Allowed client code sees complete collections: it runs once all rows of the result (and of its collections) are read; single queries still stream one result at a time. | Must |
| QRY-9 | Captured variables always become parameters. Constants that can carry user data (`string`, `char`, `byte[]`, date/time types, `Guid`, `decimal`), whether written in the lambda, built with `Expression.Constant` or folded by the compiler, are sent as parameters too; `null`, `bool`, numbers, enums and the empty string stay literals. Constants remain part of the query shape (one plan per distinct value), except lists, which are values like captured ones. Local collections in `Contains`, and literal lists, are parameterized in a way that keeps the plan cache effective. Details: [providers.md](providers.md#constants-and-parameters). | Must |
| QRY-10 | Translated plans are cached by expression shape, so repeated execution does no translation work. The caches (query plans, query shapes, `ExecuteUpdate`/`ExecuteDelete` plans) hold at most 10,000 entries each per context type and evict the least recently used entries beyond that; the first eviction logs warning 20520, and metrics report the entries and misses ([diagnostics.md](diagnostics.md#query-caches)). Constants are part of the shape: capture changing values in variables instead of building `Expression.Constant` nodes. | Must |
| QRY-11 | `ToQueryString()` shows the SQL for a query, with each parameter declared with the type it is sent with. | Must |
| QRY-12 | `TagWith("…")` adds a SQL comment to the statement, for queries and `ExecuteUpdateAsync`/`ExecuteDeleteAsync`. The tag text is not part of the query shape: queries that differ only in their tags share one plan. | Should |

### 8.4 Relationships (REL)

| ID | Requirement | Priority |
|---|---|---|
| REL-1 | One-to-many and one-to-one relationships with reference and collection navigations, configured by convention, attributes or Fluent API. Every relationship needs an **explicit FK property** (no shadow FKs). An FK property found by naming convention is used by one relationship only: two navigations to the same principal need one FK property each (`CustomerId`, `PayerId`) or an explicit `HasForeignKey`/`[ForeignKey]`. Self-referencing relationships (`Manager`/`Reports`) are paired by convention, and `[InverseProperty]` can be put on either side. | Must |
| REL-2 | Navigations work in every query clause. A reference navigation becomes a JOIN (INNER when required, LEFT when optional). A required navigation to an entity with a query filter is an INNER JOIN to the filtered rows, so a dependent whose principal is filtered out is filtered out too. As in EF Core, this applies to the result rows: after `Skip`/`Take`, `Distinct` or a set operation the page is taken first, so a page can come back short. An included collection drops such elements in single and split queries alike. Make the relationship optional if that is not wanted. A collection navigation becomes a subquery or EXISTS (`Any`, `Count`, `Sum`, …). | Must |
| REL-3 | `Include`/`ThenInclude` load related entities in the same query. Inverse navigations inside the loaded result are connected (each order in `customer.Orders` has `Customer` set to that customer). Collection navigations may be declared as `List<T>`, `IList<T>`, `ICollection<T>`, `IEnumerable<T>`, `IReadOnlyCollection<T>`, `IReadOnlyList<T>` (filled as `List<T>`), `HashSet<T>`, `ISet<T>`, `IReadOnlySet<T>` (`HashSet<T>`), `Collection<T>`, `ObservableCollection<T>` or `T[]`. An existing collection that can be added to is filled in place; one that can't (an array, `[]` for an interface type, a read-only wrapper) is replaced through the setter, init accessor or backing field. A navigation whose type can't be added to and that has none of these is a model error. Included collections are never left null. | Must |
| REL-4 | **Identity resolution per query:** rows with the same key produce a single instance within one query result. No instance is ever shared between two queries. | Must |
| REL-5 | The default is a single query, as in EF. When a query includes 2+ collection navigations and neither `AsSplitQuery()` nor `AsSingleQuery()` is called, EF Micro logs a warning (and the analyzer flags the call site) suggesting `AsSplitQuery()`. The warning is logged once per query shape and logger factory, not on every execution. | Must |
| REL-5a | `AsSplitQuery()` loads each collection Include in its own statement to avoid cartesian explosion. The statements are not transactional on their own (§11). | Should |
| REL-6 | Filtered Include: `Where`, `OrderBy`, `Skip` and `Take` inside `Include`. | Should |
| REL-7 | Many-to-many through an explicit join entity (two one-to-many relationships). | Must |

### 8.5 Writing data (WRT)

| ID | Requirement | Priority |
|---|---|---|
| WRT-1 | `InsertAsync(entity)` inserts one row right away and writes store-generated values (identity, defaults, computed columns, rowversion) back into the instance in the same round trip (`OUTPUT` / `RETURNING`). Values of store-generated properties are never sent, even when the entity holds one (MAP-10). An insert that affects no row (a trigger or rule skipped it) throws `MicroUpdateException`, except one that a SQL Server `INSTEAD OF` trigger skipped and that reads no values back. | Must |
| WRT-2 | `InsertRangeAsync(entities)` uses as few batched statements as the parameter limit and `MaxBatchSize` (default 42 rows per command) allow, writes generated values back, and is atomic as a whole, also inside a `TransactionScope` whose connection does not enlist (`Enlist=false`). When the provider reports which statement failed, `MicroUpdateException.EntityIndex` names the entity. | Must |
| WRT-3 | `UpdateAsync(entity)` updates every mapped, non-generated column of the row matched by primary key (and by concurrency token, if there is one). It throws `MicroConcurrencyException` when 0 rows are affected, as EF does. Columns generated on add are never written by `UpdateAsync`. | Must |
| WRT-4 | `DeleteAsync(entity)` deletes the row matched by key (and token), with the same 0-row rule. | Must |
| WRT-5 | `ExecuteUpdateAsync`/`ExecuteDeleteAsync` work on any query, using the EF Core 10 setter API (values or expressions), and return the number of rows the statement changed (on SQL Server from `@@ROWCOUNT`, so triggers and `SET NOCOUNT ON` don't change it). Global query filters apply. Setter values that read other tables (navigations) need a query of `Where` and inner joins only: no paging, `DISTINCT`, `GROUP BY` or optional navigations. Database errors are thrown as `MicroUpdateException`. | Must |
| WRT-6 | **Writes are shallow:** navigation properties are ignored and FK properties must be set. There is no client-side cascade; cascades defined in the database still run. | Must |
| WRT-7 | On SQL Server tables with triggers, a model flag (`HasTrigger`, as in EF) switches the read-back of generated values to a trigger-safe form, which returns them as the triggers left them. | Must |
| WRT-8 | ~~Sync counterparts~~. Dropped: write APIs are async-only (decision 2026-12-16). | — |
| WRT-9 | Partial update by key: `UpdateAsync(entity, e => new { e.Status, e.Total })` writes only the selected columns. | Could |

### 8.6 Transactions and connections (TX)

| ID | Requirement | Priority |
|---|---|---|
| TX-1 | Outside a transaction, each write call is atomic on its own (multi-statement batches get an implicit transaction). Inside a transaction, every entity write gets its own savepoint, so a failed write undoes only itself and the transaction stays usable, also on PostgreSQL. | Must |
| TX-2 | `BeginTransactionAsync([isolationLevel], [cancellationToken])`: every operation on that context uses the transaction until commit or rollback. Disposing without a commit rolls back (disposing while an operation still runs in the transaction throws, and the rollback happens when that operation ends). Committing a transaction the database already rolled back (PostgreSQL after a failed command) throws; a failed commit ends the transaction. | Must |
| TX-3 | While a transaction is active (explicit, external, or an ambient `TransactionScope` on connections that enlist in it, so not with `Enlist=false`), concurrent operations on the same context instance throw a clear error. Commit, rollback and savepoint calls count as operations. | Must |
| TX-4 | Interop: `UseTransaction(DbTransaction)` and an existing `DbConnection`, so EF Micro, Dapper and raw ADO.NET can share one connection and transaction. This is also the escape hatch for raw SQL until V2. `UseTransaction` exposes the transaction as `CurrentTransaction`; the caller still owns it (disposing the wrapper or the context does not roll it back). A transaction on a configured `DbConnection` that was not passed to `UseTransaction` gives an `InvalidOperationException` that names `UseTransaction` for `InsertRangeAsync`, and on SQL Server (SqlClient needs the transaction on every command) for every operation; PostgreSQL runs the other operations in that transaction. | Must |
| TX-5 | An ambient `System.Transactions.TransactionScope` is honored (through ADO.NET enlistment). `BeginTransactionAsync` throws in it, unless the connection does not enlist. A connection that does not enlist (`Enlist=false`) gets its own implicit transaction for `InsertRangeAsync`, which then commits independently of the scope. In a scope, a failed write undoes only itself: single-row writes on PostgreSQL through a savepoint in the write's own command, on SQL Server through statement atomicity; `InsertRangeAsync` through a savepoint on both (`SAVEPOINT`/`RELEASE SAVEPOINT` on PostgreSQL, two extra round trips; `SAVE TRANSACTION` on SQL Server, one). Where there is no savepoint (SQL Server in a distributed transaction, or with `TransactionManager.ImplicitDistributedTransactions` enabled, because SQL Server cannot promote a transaction that has one), a failed range rolls the scope back instead. When a failed command aborted the scope's transaction (on PostgreSQL any failed query, `ExecuteUpdate` or `ExecuteDelete`; on SQL Server errors such as a failed conversion, or any error under `XACT_ABORT ON`), EF Micro rolls the scope back, so later operations in it fail and completing it throws `TransactionAbortedException`, instead of committing nothing silently (PostgreSQL) or running the later operations without a transaction (SQL Server). | Should |
| TX-6 | Savepoints. Use plain identifiers that are not SQL keywords as savepoint names (Npgsql sends `check` or `order` unquoted). | Could |

### 8.7 Global query filters (FLT)

| ID | Requirement | Priority |
|---|---|---|
| FLT-1 | `HasQueryFilter` per entity type, with multiple **named** filters per entity (EF 10 style). | Must |
| FLT-2 | Filters apply wherever the entity is queried: top level, navigation joins, `Include`, subqueries, `FindAsync`, `ExecuteUpdate`/`ExecuteDelete`. Inside a filter that queries its own entity type (directly, through a navigation or through another entity type's filter), only the filters already being applied are left out; the entity type's other filters apply. A navigation such a filter reads is joined again, with all filters, when the query itself reads it. | Must |
| FLT-3 | A filter can reference context members (`e => e.TenantId == TenantId`). The value is taken per context instance and sent as a parameter, whether the filter is written in `OnModelCreating`, in an `IEntityTypeConfiguration<T>` that receives the context (constructor parameter or field), or in a static helper that receives it. A filter may also use a query captured in `OnModelCreating`, or the context's own sets, also written `Set<T>()` (`allowed.Contains(o.TenantId)` with `allowed = Memberships.Where(m => m.UserId == UserId).Select(m => m.TenantId)`): it is inlined as a subquery that runs with the executing context's values. Such a query must be typed `IQueryable<T>`; one typed as `IEnumerable<T>` is a model error. A filter that reaches the context through a method, property getter or delegate of another object (`config.CurrentTenant()`), anywhere in a captured object graph, can't be rebound and is a model error. Any other captured value (a local variable, a parameter, a service held by a configuration class) would stay the first instance's, so it is an error too: at build time where the code shows it (EFM1014), else when the model is built. `MicroFilter.Shared(value)` allows one value that all contexts share, with warning 20600 when the model is built. Constants and static members are allowed. | Must |
| FLT-4 | `IgnoreQueryFilters()` turns off all filters, or the named ones (`IgnoreQueryFilters(["SoftDelete"])`), **for the whole query**: called on a subquery or on one operand of `Concat`/`Union`, it still applies to every entity type in the query. A name that no entity type in the query has as a filter throws. | Must |
| FLT-5 | Filters can opt in to entity-based writes: `HasQueryFilter("Tenant", e => e.TenantId == TenantId, applyToWrites: true)` adds the filter to the WHERE clause of `UpdateAsync`/`DeleteAsync`. A row outside the filter counts as 0 affected rows and throws `MicroConcurrencyException`, which looks the same as a missing row, so it reveals nothing about other tenants. Filters without the flag (e.g. soft delete) don't apply to these writes, as in EF. A write-applied filter that uses a navigation is a model error. | Must |
| FLT-6 | Inserts are never constrained by filters. The docs say so prominently ([README](https://github.com/rarugitu/ef-micro#query-filters)): the application sets `TenantId` on new entities. Likewise, an `applyToWrites` filter checks the row *as stored*, so `UpdateAsync` can still change `TenantId` itself; the application must not let callers set it. | Must |

### 8.8 Optimistic concurrency (CON)

Without a tracker there is no "original value", so EF Micro supports only tokens whose expected value is the one currently on the entity.

| ID | Requirement | Priority |
|---|---|---|
| CON-1 | Database-generated tokens: SQL Server `rowversion` (`[Timestamp]`/`IsRowVersion()`) and PostgreSQL `xmin`. Updates and deletes add `AND token = @token`, and updates read the new token back into the entity. A `ValueGeneratedOnAddOrUpdate()` token may be NULL: it matches while the row's token is NULL too. | Must |
| CON-2 | Application-managed version counters (`int`/`long` with `[ConcurrencyCheck]`, not nullable): EF Micro checks the current value and increments it in the same statement. `ExecuteUpdateAsync` increments the counter too, unless a `SetProperty` call sets it, so a later `UpdateAsync` of an entity read before it fails. | Must |
| CON-3 | When 0 rows are affected, `MicroConcurrencyException` is thrown with the entity type and key. The key values are on `KeyValues`; the message includes them only with sensitive data logging. | Must |
| CON-4 | Model validation rejects concurrency tokens on ordinary business columns, because they would need tracked original values. | Must |

### 8.9 Value objects and converters (VAL)

| ID | Requirement | Priority |
|---|---|---|
| VAL-1 | Complex types (`[ComplexType]` on classes and records, or `ComplexProperty` for classes, records and structs): mapped to columns of the owner's table (default column names like `Address_City`), including nested complex types, but not recursive ones (a complex type can't contain itself, directly or through another complex type). They are usable in queries (`c.Address.City == "Kraków"`) and in writes. | Must |
| VAL-2 | Optional (nullable) complex types. An optional complex type needs at least one required member, so that a stored instance can be told from a missing one. Members of an optional struct are queryable through `HasValue` and `Value` (`b.Size.Value.Width`). | Should |
| VAL-3 | Value converters: `HasConversion<TProvider>()`, `HasConversion(to, from)`, reusable `ValueConverter<TModel, TProvider>`, and model-wide conventions (`ConfigureConventions`, e.g. every `Money` property). `HasConversion(null)`, or `HasConversion<T>()` with the property's own type, opts one property out of a model-wide converter. | Must |
| VAL-4 | Built-in converters: enum ↔ string or number, `Guid` ↔ string or bytes, `bool` ↔ number or string. Enum names are read exactly first, then ignoring case; a number in the text is read as that value. `HasConversion<string>()` on `bool` writes `"true"`/`"false"` and reads only those two strings (ignoring case); `HasConversion(new BoolToStringConverter("0", "1"))` stores another pair, for example columns written by EF Core's default conversion. Unknown stored text is an error that names the column and property. | Must |
| VAL-5 | Converted values translate correctly in comparisons, `Contains` and parameters. Strongly typed IDs (`record struct CustomerId(int Value)`) work as keys and FKs. An FK property without its own conversion takes the conversion and column facets of the principal key. | Must |

`ValueComparer` is deliberately left out: it exists only for change tracking.

### 8.10 Providers (PRV)

| ID | Requirement | Priority |
|---|---|---|
| PRV-1 | `Rarugitu.EfMicro.SqlServer`: Microsoft.Data.SqlClient, SQL Server 2019+ and Azure SQL. | Must |
| PRV-2 | `Rarugitu.EfMicro.PostgreSql`: Npgsql, PostgreSQL 15+. | Must |
| PRV-3 | A provider SPI (dialect, type mapping, SQL generation, method translators), public but marked experimental in 1.0. | Should |
| PRV-4 | Provider-specific functions (e.g. `DATEDIFF`, `ILIKE`). *Not implemented yet.* | Could |

### 8.11 Diagnostics (DIA)

| ID | Requirement | Priority |
|---|---|---|
| DIA-1 | `ILogger` logging of the executed SQL, duration and row count. For a query, the duration is the execution time (until the reader opened); the line is written when the reader is closed and also gives the rows read and the total time (`Executed DbCommand (12ms, 30 rows read in 1215ms)`). Parameter values are logged only with `EnableSensitiveDataLogging()`. The SQL text never contains user data, whether captured or written as a constant (QRY-9). | Must |
| DIA-2 | `ActivitySource` spans and `Meter` metrics that follow the OpenTelemetry database semantic conventions. A command's span is current while the command executes, so the driver's span is its child; a query's span lasts until its reader is closed. `db.client.operation.duration` is the execution time. `error.type` is the database's error code (SQLSTATE, SQL Server error number). | Should |
| DIA-3 | Roslyn analyzers: report whether each call site is precompiled (info), detect untranslatable expressions at build time where possible (an error in the final projection, QRY-8), surface model errors at build time (warning), report a derived context that loses the configuration classes of its base context (an error, MAP-3), report a query filter that captures a value without reading it through the context (an error, FLT-3), and flag 2+ collection Includes in one query (warning, REL-5). *Partial: model errors (EFM1001–1003, 1006, 1008), REL-5 (EFM1004), client evaluation (EFM1012), configuration classes (EFM1007, EFM1011, EFM1013), query filters (EFM1014) and informational checks (EFM1005, EFM1009, EFM1010) exist; precompilation status and a check of conditions and sort keys don't. Planned: a warning for query expressions that aren't AOT-clean in NativeAOT apps.* | Should |
| DIA-4 | A command interceptor hook. It runs for every command: queries (each statement of a split query), `FindAsync`, `ExecuteUpdateAsync`/`ExecuteDeleteAsync` and the entity writes. An exception from an executed hook doesn't undo a single-row write (`InsertAsync`, `UpdateAsync`, `DeleteAsync`); for `InsertRangeAsync` it undoes the whole range. | Could |

## 9. Non-functional requirements

### Performance and footprint

The targets below are initial values. BenchmarkDotNet measures them against real databases; current results are in [benchmarks.md](benchmarks.md). *Planned, not done: running the benchmarks in CI and failing the build on a regression of more than 10%.*

| Metric | Target |
|---|---|
| Precompiled query, warm (1 row by key; 100-row list) | Mean time ≤ Dapper + 5%; allocations ≤ Dapper |
| Dynamically composed query, warm plan cache | ≤ EF Core 10 `NoTracking` (time and allocations) |
| Cold start (context creation + first query, 100-entity model) | No ratio target: measured and reported against EF Core 10 without a compiled model, and kept from regressing. The original target, ≥ 5×, was dropped as unreachable (see below). |
| `InsertAsync` (1 row) / `InsertRangeAsync` (1,000 rows) | ≤ Dapper + 10% / ≤ EF Core 10 `AddRange` + `SaveChanges` |
| Context instance creation | No model work; allocation-light |
| Package size (core + one provider) | < 1 MB of IL |
| Dependencies | Only the ADO.NET provider and `Microsoft.Extensions.*.Abstractions` (DI, Logging). The driver majors follow the .NET major, as for EF Core's providers: the 10.x packages depend on Npgsql 10.0.x and Microsoft.Data.SqlClient 6.1.x. |

**Cold start, realistically.** The first query pays for the ADO.NET provider's own start-up, which no library on top of it can avoid. In the reference measurement, Npgsql alone reaches its first result in about 70 ms, Dapper in about 91 ms, EF Micro in about 114 ms and EF Core 10 in about 483 ms. That makes EF Micro about **4.2×** faster than EF Core. 5× would mean finishing within about 6 ms of Dapper while also building a 100-entity model and translating LINQ, and the remaining time is JIT compilation spread over hundreds of methods. With EF Micro's assemblies compiled ahead of time (`PublishReadyToRun`), it measured 5.3×; under NativeAOT, start-up is a few milliseconds. Numbers and analysis: [benchmarks.md](benchmarks.md#cold-start-work-fb121dd).

### Native AOT and trimming

- The library has zero trim/AOT warnings. A reference app publishes with NativeAOT and runs every V1 feature (done for PostgreSQL and SQL Server, in CI: `samples/Rarugitu.EfMicro.AotSample`, which suppresses the compiler-side warnings of its own query expressions with justifications; it includes collection projections of enums, `short`, `long?` and `DateOnly`). The SQL Server build also exempts the per-assembly warning summaries (IL2104/IL3053) of `Microsoft.Data.SqlClient` and `System.Configuration.ConfigurationManager`, which are not trim-clean.
- Positional records are recognized by the `Deconstruct` method the compiler adds, which trimming would remove: the generator keeps it for every record that a query expression constructs. For a record that only a query expression built at run time constructs, the application keeps it (`[DynamicDependency("Deconstruct", typeof(Row))]`); without it, reading the record's members in SQL is an error.
- Collection projections of value types work under NativeAOT: common BCL value types are compiled in, and the generator registers the others (enums, user structs) that appear in query expressions. A query expression built at run time that projects a collection of an enum or a user struct needs `GeneratedCodeRegistry.RegisterCollectionElement<T>()` at startup (or a projection into a class). The generator doesn't register element types nested in a generic type or marked `[Obsolete(error: true)]` (generated code can't name them), so such projections fail under NativeAOT even in written queries; project them into a class, or register a closed nested type (`Repo<int>.Row`) yourself.
- Warnings an application can still get are documented with workarounds: anonymous-type and member-init projections (IL2026), array literals in queries (IL3050), the SQL Server client (`Microsoft.Data.SqlClient` is not trim-clean), and `InvariantGlobalization`, which the SQL Server client doesn't support.
- No runtime assembly scanning, no proxies. EF Micro emits no IL itself; under the JIT, query shapers and the reflection fallback's accessors are compiled with `Expression.Compile`, which is interpreted under NativeAOT.
- Queries that can't be precompiled still work under AOT, with a documented performance cost, and the analyzer flags them. *Today no query is precompiled: every query is translated at run time on its first execution, and its shaper runs interpreted under AOT. That cost is documented in the README; the analyzer part is not done.*

### Compatibility

- Targets **.NET 10 (LTS)** and is tested on .NET 10 and .NET 11. (.NET 8 and 9 reached end of support in November 2026.)
- Nullable reference types are annotated across the public API.

### Security

- Values that can carry user data are always sent as parameters, whether captured or written as constants (QRY-9), and identifiers are always quoted by the provider. The literals EF Micro still renders (`null`, booleans, numbers, enums, the empty string) don't come from user input, and PostgreSQL string literals are written so that `standard_conforming_strings` doesn't matter.
- Parameter values, provider error text, and key values and query constants in exception messages are kept out of logs and messages unless sensitive-data logging is explicitly enabled. An expression in a message keeps its names, structure, numbers, `bool`s and enum values; other constants show as `'?'`, objects as `value(Type)`.

### Quality

- The translation test suite runs on both providers against real databases (Testcontainers).
- The in-scope cases from EF Core's Northwind query tests (MIT-licensed, with attribution) are ported. At least 90% of them must pass on both providers for 1.0. *Done (2026-12-18): 3,462 of 3,580 cases pass (96.7%) on each provider; the 118 others are listed with their reasons in `Gaps.cs`.* Tests that need something this document leaves out are excluded in `import.py`, and tests where EF Micro differs on purpose check its own behavior (`Overrides.cs`); both give the reason. The test project allows client evaluation, which EF Core's tests expect (QRY-8).

## 10. Architecture principles

This section gives direction only; a separate technical design will cover the details.

- **Three parts:** *Core* (model, LINQ → SQL syntax tree, execution, materialization contracts), *Providers* (dialect, type mapping, rendering the syntax tree to SQL, ADO.NET specifics) and a *Generator* (a Roslyn incremental source generator plus analyzers, shipped inside the core package).
- **At compile time, the generator:**
  - emits per-entity metadata, property accessors and constructor factories, so the runtime needs no reflection for the types it describes (a reflection fallback covers the types it can't name or see);
  - discovers `IEntityTypeConfiguration<T>` implementations;
  - **precompiles queries** (*not implemented yet*) whose shape is visible at the call site, using C# interceptors. Each one becomes a query plan: a translated syntax tree, parameter extractors and a materializer.
- **Plans don't depend on the dialect.** A plan is rendered to SQL text once per (plan, provider, model) on first execution. That way Fluent API configuration, naming conventions and a provider chosen at runtime still apply to precompiled queries.
- **At runtime:**
  - the model is built once per context type, from the generated metadata plus `OnModelCreating`;
  - a runtime LINQ translator handles dynamically composed queries (conditional `Where` chains across methods), with a plan cache keyed by expression shape;
  - under JIT, query shapers (projections) compile to delegates with `Expression.Compile`. Under AOT, entity materialization uses the generated accessors, and shapers run interpreted.
- The runtime translator is the reference implementation, and the precompiled path must produce identical SQL. The test suite will check this once precompilation exists.

## 11. Behavioral differences from EF Core

The [migration guide](migrating-from-ef-core.md) maps EF Core's API to EF Micro's; this section lists where the behavior differs, and why. Provider-specific translations are in [providers.md](providers.md).

### Writes

| EF Core | EF Micro | Why |
|---|---|---|
| `Add`/`Update`/`Remove` + `SaveChanges()` | `InsertAsync`/`UpdateAsync`/`DeleteAsync` run immediately. | No change tracker: each call is one predictable statement (principle 1). |
| `SaveChanges` writes only the changed columns | `UpdateAsync` writes **all** columns. Use `UpdateAsync(entity, e => new { … })` (WRT-9) or `ExecuteUpdateAsync` for partial updates, and a concurrency token against lost updates. | Without a tracker there are no original values to compare. |
| Saving a graph inserts or updates related entities | Writes are shallow. Navigations are ignored, and you set the FKs. | Writes touch only the root entity (Appendix B). |
| `SaveChanges()` and `SaveChangesAsync()` | Write APIs are async-only. | Decision Q6 (Appendix B). |
| An explicit non-default value for a store-generated key is inserted (SQL Server through `IDENTITY_INSERT`) | Values of store-generated properties (identity-like keys by convention, `ValueGeneratedOnAdd`, computed columns, row versions) are never sent, and the database's value is written back over them. Configure `ValueGeneratedNever()` or `[DatabaseGenerated(None)]` to insert explicit keys; a NOT NULL error on such a key says so. | One rule per property, with no "was this value set?" guess and no `IDENTITY_INSERT` statements or permissions. |
| A `ValueGeneratedOnAdd` property is saved by updates when it changed | `UpdateAsync` never writes columns generated on add. | Without original values, a changed value can't be told from the generated one. |
| `ExecuteUpdate` doesn't touch concurrency tokens | `ExecuteUpdateAsync` increments `[ConcurrencyCheck]` version counters (CON-2), unless a `SetProperty` call sets them. | A later `UpdateAsync` of an entity read before the set-based update then fails instead of overwriting it. |
| `ExecuteUpdate`/`ExecuteDelete` return the ADO.NET count (-1 under SQL Server's `SET NOCOUNT ON`, trigger rows included) | They return the rows the statement changed (SQL Server: `SELECT @@ROWCOUNT`). | The ADO.NET value is not reliable on SQL Server. |
| `ExecuteUpdate`/`ExecuteDelete` throw the provider's exception | They throw `MicroUpdateException`, with the provider exception as `InnerException`. | One exception type for every failed write. |
| `ExecuteUpdate`/`ExecuteDelete` work on keyless entity types mapped to tables | Every write to a keyless entity type throws (MAP-8). | Keyless types are read-only; use a keyed entity type or ADO.NET for such tables. |
| Writes by key ignore global query filters | Same by default; a filter marked `applyToWrites: true` also constrains `UpdateAsync`/`DeleteAsync`. | Tenant isolation for entity writes (FLT-5). |

### Model and mapping

| EF Core | EF Micro | Why |
|---|---|---|
| Shadow FKs allowed; a second navigation to the same principal gets a shadow FK | An explicit FK property is required, and an FK property found by naming convention serves one relationship only: the second navigation is a model error until it has its own FK property. | No tracker to keep shadow values (REL-1). |
| Skip-navigation many-to-many | Use an explicit join entity. | Skip navigations need tracked join rows. |
| `[ConcurrencyCheck]` on any column | Only database-generated tokens or version counters. | Other tokens need tracked original values (CON-4). |
| Configuration classes are applied only by `ApplyConfiguration`, or by `ApplyConfigurationsFromAssembly` (every class to every model) | The generator applies the classes of the context's assembly that have no constructor with parameters to the entity types each context reaches, before `OnModelCreating`, unless the context configures that entity type with a class itself (MAP-3). | An AOT-safe replacement for assembly scanning, scoped per context so one context's classes don't leak into another. |
| `ApplyConfiguration` always runs `Configure` | A call of a class the generator already applied automatically to that entity type for the context does nothing; every other call runs, as in EF Core. | A hand application the generator can't see doesn't run a class twice. |
| `OnModelCreating` runs once per model cache key (`IModelCacheKeyFactory`) | The model is built once per context type, provider and naming convention, with the first instance; there is no model cache key. Instance values read in `OnModelCreating` are the first instance's. In query filters, values read through the context are read per instance (FLT-3); any other captured value, such as a scoped service in a local variable, is an error unless the filter allows it with `MicroFilter.Shared(value)`. | Creating a context stays O(1) (CTX-3). |
| A query filter is rebound to the executing context wherever an expression has the context's static type | Every reference to the context instance that built the model is rebound, whatever its static type (closures, configuration classes, `object`-typed chains). A filter that reaches the context through a method, property getter or delegate of another object is a model error. | EF Core silently keeps the first instance's value in those cases, which leaks data between tenants. |
| Some facets and names are not validated (`HasMaxLength(0)`, `HasPrecision(50, 60)`, `ToTable("")` are accepted; `IsRequired(false)` on an `int` and `HasPrecision` on a `string` or `int` are ignored; a PostgreSQL max length above 10485760 fails only when the table is created) | These are model errors, and so are precisions outside the provider's range (fractional seconds above 7 on SQL Server or 6 on PostgreSQL) and configured store types with a length the database rejects (`nvarchar(5000)`). A max length above SQL Server's 4000/8000 maps to `(max)`, as in EF Core. | Fail when the model is built, not at the first SQL statement (MAP-11). |
| `HasConversion<string>()` on `bool` stores `"1"`/`"0"` and reads any other text as `false` | It stores `"true"`/`"false"`, and any other text is an error. Use `HasConversion(new BoolToStringConverter("0", "1"))` for columns written by EF Core. | Corrupt data is reported instead of read as `false`. |
| Include adds to an existing collection and throws for arrays and read-only collections; `ICollection<T>`, `IEnumerable<T>` and `IReadOnlyCollection<T>` navigations are created as `HashSet<T>` | Arrays and read-only collections are replaced through the setter or backing field; interface-typed navigations are created as `List<T>` (REL-3). | Supports the immutable collection shapes common in DDD entities; a list keeps the rows in query order. |

### Queries

| EF Core | EF Micro | Why |
|---|---|---|
| Constants in the query are inlined into the SQL | Constants that can carry user data (`string`, date/time types, `Guid`, `decimal`, …) are sent as parameters (`@__0`); `null`, booleans, numbers and enums stay literals (QRY-9). | No value ever becomes SQL text, and values stay out of logs and traces. |
| The final `Select` runs code without a translation on the client, without saying so; `db.Orders.Where(func)` with a delegate loads the whole table | Both are errors, at build time (EFM1012) and for the `Select` also at run time, unless client evaluation is allowed; then a warning says for how many rows the code ran (QRY-8). | Loading rows to compute in memory should be a decision, not a side effect of how a query is written. |
| `DateTime.Now`/`UtcNow` are translated to the database clock | They are evaluated on the client each time the query runs and sent as parameters. | Row-independent expressions are evaluated on the client, like captured values (QRY-9). |
| Ordering comparisons, `OrderBy` and `Min`/`Max` on enums stored as strings compare names | Rejected with a translation error: store the enum as a number, or compare for equality. | Ordering by name is rarely what the code means. |
| A member that a constructor sets can't be read in a later operator: `Select(o => new Row(o.Id, o.Name)).OrderBy(r => r.Name)` is rejected for every type | Translated for positional records (class and struct), tuples, `KeyValuePair` and the parts of dates, whose constructors keep their arguments. Rejected for any other type, for a record member that the record declares itself, and for keys and `==` made of such objects; the error says to use a positional record, an anonymous type or an object initializer. An ordinary class stays valid as the result, and `Distinct` and set operations on it compare the constructor's arguments, as in EF Core. Limit: a record compiled without EF Micro's generator that redeclares a member as an auto-property (`{ get; init; } = Name.Trim()`) can't be told from one that doesn't. | A constructor can change a value (trim, round, clamp); filtering, sorting or joining on the original would silently give other rows. |
| Comparing or combining (`==`, `<`, `+`, `??`, `?:`, join keys, `Contains`, `Union`/`Concat`/`Intersect`/`Except`) two properties stored through different value converters compares the stored values, and `SetProperty(x => x.A, x => x.B)` copies the stored value | Rejected with a translation error, unless the conversions are known to be equal: built-in conversions of the same types, numbers and enums stored as numbers of any size, converters whose expressions and captured values are the same, and a foreign key with its principal key. Two limits: converters without expressions (a `ValueConverter` subclass that overrides the delegates) are taken to be equal when they have the same class, and a conversion that keeps the type (a `DateTime` stored as UTC, a rounded `decimal`) is taken to leave the value comparable. | 250 stored hundredths are not 250. Converters are code, so not every difference can be seen. |
| `IgnoreQueryFilters` with an unknown filter name is ignored | It throws. | A typo would otherwise keep the filter silently. |
| A required navigation to an entity with a query filter logs a model warning | No model warning. Rows are selected as in EF Core: the INNER JOIN drops dependents whose principal is filtered out, after paging, so a page can come back short (REL-2). | Model building has no logger. |
| `AsNoTracking()`, `AsTracking()` | `AsNoTracking()` is a no-op, so EF Core code compiles; `AsTracking()` doesn't exist. | No query can track; a compile error is the honest answer for `AsTracking()`. |
| `TagWith` text is part of the compiled-query cache key | Tags are not part of the query shape; the comment is rendered per execution. | Dynamic tag texts (request ids) would otherwise fill the plan cache. |
| `TrimStart(char)`/`TrimEnd(char)` translate on SQL Server 2022 | Not translated on SQL Server (one or several characters). | SQL Server 2019 is supported and has no `LTRIM(x, chars)`. |
| Context is not thread-safe: a second operation, also while a query streams, throws | Outside a transaction, concurrent operations on one context are safe, each on its own pooled connection; an operation started while a query streams opens another connection. Inside a transaction (explicit, external, or an ambient `TransactionScope` on enlisted connections) they throw (TX-3). | An EF Micro context holds no per-query state (CTX-4). |
| `Find` may return a tracked instance | `FindAsync` always queries the database. | There is no cache. |
| Identity map across the context's lifetime | Identity resolution within a single query only. | No tracker. |
| Lazy and explicit loading | Not available. Use `Include`, a projection or a second query. | Lazy loading hides when SQL runs (principle 1). |
| Provider differences leak through, as in EF Core | String comparisons follow the database collation (case-insensitive by default on SQL Server, case-sensitive on PostgreSQL), and so do comparisons of `char` properties, which are stored as text. `NULL` sorts first on SQL Server and last on PostgreSQL for ascending order. `Math.Round` on a midpoint and `DATEADD` truncation follow the database's rules. `Trim()` removes spaces only, and SQL Server's `Length` (`LEN`) ignores trailing spaces. Joins on anonymous composite keys compare members with `=`, so null members never match. | Using the database's own operators keeps indexes usable; EF Core behaves the same. |

### Types and parameters

| EF Core | EF Micro | Why |
|---|---|---|
| SQL Server decimal parameters use the column's facets, so SqlClient drops extra digits | Parameters are widened to the value's own digits: comparisons and arithmetic follow C#, and writes are rounded by the database to the column's scale. | No silent loss of digits. |
| SQL Server `(decimal)x` casts to `decimal(18,2)` | Integers are cast to an exact `decimal(p,0)`, floating-point values to `decimal(38,18)`. | Same reason. |
| SQL Server `datetime2(n)` parameters are sent with n digits | They are sent with 7 digits, so a value with more digits than the column does not match its rounded row. | No client-side rounding: the database rounds on write and compares exactly. |
| SQL Server `money` parameters are sent as `money` | They are sent as `decimal`, widened to the value's digits. | The same rule as for other decimals. |
| Npgsql: a store type needs a type Npgsql knows | Strings for other PostgreSQL store types (`citext`, native enums) are sent untyped and read by PostgreSQL as the column's type. | Works without registering types with Npgsql. |
| PostgreSQL `timestamptz`: Npgsql throws its own exception for `Local` and `Unspecified` `DateTime` values | `Local` values are converted to UTC; `Unspecified` values throw EF Micro's `InvalidOperationException`, on every path that sends a value ([providers.md](providers.md#postgresql-datetime-rules)). | A `Local` value has one correct instant, an `Unspecified` one has none. |
| SQL Server `time`: an out-of-range `TimeSpan` reaches SqlClient, which throws `OverflowException` | EF Micro throws `InvalidOperationException` before sending, without the value in the message. | A clear error, and values stay out of messages. |

### Diagnostics

| EF Core | EF Micro | Why |
|---|---|---|
| The "Executed DbCommand" log line of a query gives the execution time | Same execution time, plus the rows read and the total time until the reader closed (`Executed DbCommand (12ms, 30 rows read in 1215ms)`). | Shows slow consumers without hiding the database time. |
| Query spans are named after the operation | Single-table queries are named `SELECT <table>` and carry `db.collection.name`. | OpenTelemetry database conventions. |
| `error.type` is the exception type | `error.type` and `db.response.status_code` are the database's error code (SQLSTATE on PostgreSQL, the error number on SQL Server); other exceptions keep the type name. | Errors can be grouped by cause. |
| Compiled queries are kept in a size-limited `MemoryCache` | Plan and shape caches hold 10,000 entries per context type, evict the least recently used, and log warning 20520 at the first eviction. | Bounded memory, and a visible signal when queries put changing values into the expression tree. |

### Transactions

| EF Core | EF Micro | Why |
|---|---|---|
| One savepoint per `SaveChanges` | Every entity write in a transaction gets its own savepoint; set-based writes and queries don't. | A failed write undoes only itself, and the transaction stays usable (TX-1). |
| PostgreSQL: committing after a failed command returns normally, and nothing is saved | `CommitAsync` throws, and the transaction ends. | PostgreSQL answers `COMMIT` with `ROLLBACK` in an aborted transaction; reporting success would hide the lost data. |
| PostgreSQL in a `TransactionScope`: a failed write, query, `ExecuteUpdate` or `ExecuteDelete` aborts the transaction, and completing the scope commits nothing without an error. SQL Server: an error that rolls back the transaction (a failed conversion, `XACT_ABORT ON`) lets later commands in the scope run without a transaction | Writes get savepoints where they need them, so a failed write undoes only itself. After a failed command that aborted the transaction, EF Micro rolls the scope back: later operations in it fail, and completing it throws `TransactionAbortedException`. | Silent data loss, or writes that escape the scope, are worse than an exception (TX-5). |
| Disposing a context while a command runs in its transaction disposes the connection under the command | It throws `InvalidOperationException`; the transaction is rolled back when the operation ends (TX-2). | A busy connection is never used from two threads. |

### Not available

| EF Core | EF Micro |
|---|---|
| Migrations / `EnsureCreated` / scaffolding | Not available; the schema is managed externally. |
| `FromSql` / `ExecuteSql` | V2. Until then, share the connection with Dapper or ADO.NET (TX-4). |
| Non-generic `ModelBuilder.Entity(Type)` | Not available: it needs runtime generic instantiation, which isn't NativeAOT-safe. Use `Entity<T>()`. |
| Schema-only configuration (`HasIndex`, `HasSequence`, `HasCheckConstraint`, `HasDefaultValueSql`, …) | Not available; there are no migrations. Keep it in the EF Core model that owns the migrations. |
| Non-generic `IQueryProvider.CreateQuery`/`Execute` (used by dynamic LINQ libraries) | They throw `NotSupportedException` (not NativeAOT-safe); use the generic `CreateQuery<TElement>`/`Execute<TResult>` or the `Queryable` operators. |

### Also worth knowing

These behave as in EF Core, but are easy to miss without a change tracker:

- **Split queries are not transactional on their own.** `AsSplitQuery()` runs its statements one after another; outside a transaction each sees the data committed when it starts, so a concurrent write can give a parent without some of its children. For one consistent view, run the query in `BeginTransactionAsync(IsolationLevel.RepeatableRead)` (PostgreSQL) or `IsolationLevel.Snapshot` (SQL Server, with snapshot isolation enabled).
- **A rollback doesn't undo in-memory changes** EF Micro made to entities: generated keys and values read back, and incremented version counters. Reload such entities after a rollback; otherwise the next `UpdateAsync` of an entity with a version counter throws `MicroConcurrencyException`.
- **Inserts are never filtered** (FLT-6), and **`IgnoreQueryFilters` applies to the whole query** (FLT-4): with tenant filters, `IgnoreQueryFilters()` anywhere in a query, even in a subquery or one operand of `Concat`/`Union`, removes tenant isolation for all of it.
- **A query can't mix context instances.** Combining queryables of two context instances (a captured `otherDb.Items`, a `Concat` with another instance's set) throws before any SQL is sent.

## 12. Release plan

| Milestone | Content | Exit criteria |
|---|---|---|
| **M0: Feasibility spike** | Interceptor-based precompilation and the runtime translator for ~5 query shapes on SQL Server; benchmarks against Dapper and EF Core. | Go/no-go on the §9 performance targets and on interceptor viability. |
| **M1: Read path (SQL Server)** | Model (conventions, attributes, Fluent API), generated metadata and materializers, runtime translator for single-entity operators, DI, logging, `ToQueryString`. | QRY Must items pass on SQL Server. |
| **M2: Write path** | Insert/Update/Delete/InsertRange, generated values, `ExecuteUpdate`/`ExecuteDelete`, transactions, concurrency tokens. | WRT, TX and CON Must items pass. |
| **M3: Relationships** | Navigations in queries, `Include`/`ThenInclude`, identity resolution, split and filtered Include. | REL items pass. |
| **M4: PostgreSQL** | Npgsql provider, naming conventions, `xmin`. | Full suite green on both providers. |
| **M5: Filters, value objects, converters** | FLT and VAL items. | FLT and VAL Must items pass. |
| **M6: AOT hardening and 1.0** | Full precompilation coverage, analyzers, NativeAOT reference app, published benchmarks, documentation and EF migration guide. | §9 targets met; zero AOT warnings. |
| **M7: Follow-ups after 1.0** | SQL translation for interpolated strings (`$"{c.FirstName} {c.LastName}"`), which are client evaluation until then (EFM1012, QRY-8); `a + " " + b` is translated already. | Interpolated strings without a format or alignment are translated on both providers, with the same result as in C#, and EFM1012 no longer reports them. |

**Status (2026-12-16):** M1–M5 are done. M0 wasn't run as a separate spike: the runtime translator was built first, and interceptor precompilation is still open. M6 is partly done: the analyzers (in part), the NativeAOT sample, published benchmarks (re-run after the review fixes, see [benchmarks.md](benchmarks.md); still local runs, not on CI hardware) and the [EF Core migration guide](migrating-from-ef-core.md) exist; precompilation, the Northwind port and CI benchmarks don't.

**After 1.0 (candidates, no commitments):** upsert and bulk insert (`SqlBulkCopy`/`COPY`); SQLite and MySQL providers; scaffolding tool; raw SQL and stored procedures (**V2**); skip-navigation many-to-many; JSON columns; TPH inheritance; typed database exceptions (unique/FK violations); retry strategies; connection and materialization interceptors (a command interceptor exists, DIA-4).

## 13. Success metrics

| Metric | Target at 1.0 |
|---|---|
| Performance | All §9 targets met and published with reproducible benchmarks. |
| AOT | The reference API publishes with NativeAOT and zero warnings. |
| Familiarity | A reference app written for EF Core 10 (catalog/orders API) is ported by an EF-experienced developer in under 1 hour, and at least 80% of its query code is unchanged apart from usings and type names. |
| Translation coverage | At least 90% of the in-scope EF Core Northwind query tests pass on both providers. |
| Predictability | Zero silent client evaluations: every unsupported construct fails the build or throws, and allowed client code logs a warning. |

## 14. Risks

| Risk | Impact | Mitigation |
|---|---|---|
| LINQ translation is hard. EF Core has 10+ years of edge cases. | High | A narrow, documented V1 operator set; clear errors; EF's ported test cases; the runtime translator as single reference. |
| The C# interceptor feature changes or has IDE/tooling issues. First-party generators (ASP.NET Core's Request Delegate Generator, EF precompiled queries) use it, but its guarantees need to be checked. | Medium | Verify in M0. The runtime path always works, so precompilation is an optimization, not a requirement for correctness. |
| EF users expect behaviors that silently differ (shallow writes, full-column updates, no lazy loading). | Medium | §11 migration guide, analyzer hints, and distinct method names (`InsertAsync`, not `Add`) so code never *looks* like EF tracking code. |
| The name "EF Micro" / "Entity Framework Micro" reads as an official Microsoft or Entity Framework product (trademark, confusion). | Medium | Package IDs and namespace carry the `Rarugitu.` prefix. Reserve that NuGet ID prefix (verified-owner badge). The README and NuGet description state the project is not affiliated with Microsoft. |
| Scope creep toward EF parity. | High | Hold the non-goals list; new features must justify their runtime cost (principle 5). |
| The differentiation from linq2db and from EF with NoTracking is weaker than expected. | Medium | M0 benchmark gate; publish the numbers; keep EF familiarity measurable (§13). |

## 15. Assumptions

These defaults were chosen without asking. Any of them can be overridden.

1. Target framework is .NET 10 (LTS). Supported databases are SQL Server 2019+, Azure SQL and PostgreSQL 15+.
2. The project is open source (MIT, as in `LICENSE`) and published to public NuGet.
3. The context is registered as scoped and is cheap to create. It is safe for concurrent operations outside a transaction.
4. Untranslatable LINQ throws (EF Core 3+ behavior), and comparisons use C# null semantics.
5. Identity resolution within a single query is always on: it reduces allocations, and it's how an `Include` result is expected to look.
6. `UpdateAsync`/`DeleteAsync` throw when 0 rows are affected (EF parity).
7. Every relationship requires an explicit FK property.
8. There is no in-memory or SQLite provider in V1. Tests run against real databases through Testcontainers.

## 16. Open questions

None. Q1–Q6 were resolved on 2026-12-16 (see Appendix B).

**Action items**

- Apply to NuGet for reservation of the `Rarugitu.` package ID prefix. The packages are already public as prereleases; the reservation's status isn't recorded here.

---

## Appendix A: EF Core 10 feature matrix

Key: ✅ V1 · 🟡 V1 Should/Could · ⏭ later · ❌ dropped by design · ↻ replaced.

| Area | EF Core feature | EF Micro | Note |
|---|---|---|---|
| Context | `DbContext`, `DbSet<T>` | ↻ `MicroContext`, `MicroSet<T>` | |
| Context | `AddDbContext`, `OnConfiguring` | ✅ `AddMicroContext` | |
| Context | Context pooling | ❌ | Not needed: creating a context is O(1) |
| Context | `IDbContextFactory` | 🟡 | `IMicroContextFactory<T>`; `AddMicroContextFactory` also registers the context |
| Model | Conventions, DataAnnotations, Fluent API, `IEntityTypeConfiguration` | ✅ | |
| Model | `ApplyConfigurationsFromAssembly` | ↻ | Generator discovery (AOT-safe) |
| Model | Compiled models (`dbcontext optimize`) | ↻ | Always on, through the source generator |
| Model | Composite keys | ✅ | |
| Model | Alternate keys | ⏭ | |
| Model | Keyless entities, views | 🟡 | |
| Model | Constructor binding, records, `required`/`init` | ✅ | |
| Model | Backing fields, private setters | 🟡 | Through `UnsafeAccessor` |
| Model | Shadow properties, property bags, shared-type entities | ❌ | |
| Model | Owned types | ↻ Complex types | EF's own recommended direction |
| Model | Complex types | ✅ | |
| Model | JSON columns (`ToJson`), primitive collections | ⏭ | |
| Model | Inheritance TPH/TPT/TPC | ⏭ | |
| Model | Table and entity splitting | ❌ / ⏭ | |
| Model | Value converters | ✅ | |
| Model | Value comparers | ❌ | Change-tracking only |
| Model | Identity read-back, computed/default values | ✅ | |
| Model | Client `Guid` generation | ✅ | Version 7 on PostgreSQL, SQL Server-ordered on SQL Server |
| Model | Sequences, HiLo | ⏭ | |
| Model | Indexes, check constraints, `HasDefaultValueSql`, comments, `HasData` | ❌ | Migrations-only metadata |
| Query | Core LINQ operators, `LeftJoin` | ✅ | §8.3 |
| Query | Set operations, collection projections | 🟡 | |
| Query | Navigations in queries | ✅ | |
| Query | `Include`/`ThenInclude` | ✅ | |
| Query | Filtered Include, split queries | 🟡 | |
| Query | `AutoInclude` | ⏭ | |
| Query | Lazy loading (proxies), explicit loading | ❌ | |
| Query | Tracking / NoTracking / identity resolution | ↻ | Always no-tracking; per-query identity resolution; `AsNoTracking()` is a no-op, there is no `AsTracking()` |
| Query | Client evaluation in the final projection | ↻ | Off by default: an error unless a query, context or project allows it, then a warning (QRY-8) |
| Query | Compiled queries (`EF.CompileAsyncQuery`) | ↻ | A plan cache keyed by expression shape; automatic build-time precompilation is planned, not built |
| Query | Precompiled queries for NativeAOT (experimental in EF) | ⏭ | Planned core feature, not built yet. Queries already work under NativeAOT through the runtime translator |
| Query | Global query filters (named, EF 10) | ✅ | |
| Query | `TagWith`, `ToQueryString` | ✅ | |
| Query | `EF.Functions.Like` | ✅ | `MicroFunctions.Like` |
| Query | Other `EF.Functions`, `DbFunction` (UDF) mapping | ⏭ | |
| Query | Raw SQL (`FromSql`, `SqlQuery`) | ⏭ V2 | |
| Query | Spatial, full-text, vector, temporal queries | ⏭ | |
| Query | `GroupBy` returning groups (final `GroupBy`) | ⏭ | |
| Save | Change tracker, `Attach`, `Entry`, entity states | ❌ | |
| Save | `SaveChanges` | ↻ | Immediate `Insert`/`Update`/`Delete` |
| Save | `AddRange` | ↻ | `InsertRangeAsync`, batched |
| Save | Graph saves, client cascade, relationship fix-up on save | ❌ | |
| Save | `ExecuteUpdate`/`ExecuteDelete` | ✅ | |
| Save | `OUTPUT`/`RETURNING`, `HasTrigger` | ✅ | |
| Save | Concurrency tokens | ✅ | Database-generated tokens and version counters only |
| Save | `SavingChanges` events, `SaveChanges` interceptors | ❌ | There is no `SaveChanges` |
| Save | Stored-procedure mapping for CUD | ⏭ V2 | |
| Save | Upsert, bulk copy | ⏭ backlog | Not in EF either |
| Save | Sync `SaveChanges()` | ❌ | Write APIs are async-only |
| Tx | `BeginTransaction`, `UseTransaction`, external connection, `TransactionScope` | ✅ | |
| Tx | Savepoints | 🟡 | |
| Tx | Execution strategies (retry) | ⏭ | |
| Schema | Migrations, bundles, `EnsureCreated`, scaffolding | ❌ (scaffolding ⏭) | |
| Diag | Logging, sensitive-data logging | ✅ | |
| Diag | DiagnosticSource, metrics | 🟡 | OpenTelemetry conventions |
| Diag | Interceptors (command, connection, materialization) | 🟡 | Command interceptor (DIA-4); connection and materialization interceptors later |
| Providers | SQL Server, PostgreSQL | ✅ | |
| Providers | SQLite, MySQL | ⏭ | |
| Providers | Cosmos, InMemory | ❌ | |
| Tooling | `dotnet-ef` CLI | ❌ | |
| Tooling | Analyzers | 🟡 | |

## Appendix B: Decision log

| Date | Decision |
|---|---|
| 2026-12-15 | EF Micro must win on **EF familiarity**, **speed and footprint**, and **Native AOT**. |
| 2026-12-15 | Relationships: navigations in queries plus `Include`/`ThenInclude` with per-query identity resolution. No lazy loading. Writes touch only the root entity. |
| 2026-12-15 | Writes: immediate explicit calls (`InsertAsync`/`UpdateAsync`/`DeleteAsync`) plus set-based `ExecuteUpdate`/`ExecuteDelete`. No queued `SaveChanges`. |
| 2026-12-15 | "And vice versa" means runtime mapping in both directions only. No scaffolding, no `EnsureCreated`. |
| 2026-12-15 | V1 providers: SQL Server and PostgreSQL. |
| 2026-12-15 | API style: EF-familiar concepts and method names, with EF Micro's own type names so it can coexist with EF. |
| 2026-12-15 | V1 extras: global query filters, optimistic concurrency, value objects and converters. Upsert and bulk insert are deferred. |
| 2026-12-15 | Raw SQL and stored procedures move to V2. |
| 2026-12-16 | Q1: The name is **EF Micro** (long form **Entity Framework Micro**). NuGet IDs are `Rarugitu.EfMicro.*`. |
| 2026-12-16 | Root namespace is `Rarugitu.EfMicro`, matching the package ID. |
| 2026-12-16 | Q2: Type names are `MicroContext` / `MicroSet<T>`. |
| 2026-12-16 | Q3: Global query filters apply to `UpdateAsync`/`DeleteAsync` only when opted in per filter (`applyToWrites: true`). |
| 2026-12-16 | Q4: Upsert and bulk insert go to the backlog with no release commitment. |
| 2026-12-16 | Q5: Multiple collection Includes default to a single query, with a log and analyzer warning suggesting `AsSplitQuery()`. |
| 2026-12-16 | Q6: Write APIs are async-only. |
