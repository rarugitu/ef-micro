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
| §9 performance | Measured in [benchmarks.md](benchmarks.md). Query by key, 100-row list, Count and DTO projection meet the "≤ EF Core NoTracking" target. **Cold start misses its target:** 4.0× faster than EF Core, the target is 5×. The **precompiled-query target can't be measured**, because precompilation isn't built. Benchmarks run manually, **not in CI**. |
| §9 NativeAOT | The library has zero trim/AOT warnings, and the NativeAOT sample passes on PostgreSQL. Applications can still get warnings from anonymous-type, object-initializer and array-literal query expressions, and from the SQL Server client; see the README's [NativeAOT notes](https://github.com/rarugitu/ef-micro#nativeaot-notes). |
| §9 quality | Provider tests run against real databases in CI. **EF Core's Northwind query tests are not ported yet.** |
| §10 architecture | Source-generated metadata, accessors and materializers: done. **Build-time query precompilation with interceptors is not implemented**: every query goes through the runtime translator and its plan cache ([ARCHITECTURE.md](ARCHITECTURE.md) §8 has the design note). |
| Deliberate deviations | `MicroSet<T>` doesn't implement `IAsyncEnumerable<T>` (QRY-1). Database error text is copied into exception messages only with sensitive data logging. |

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
2. **Fail at translation, never silently.** LINQ that can't be translated throws, naming the failing expression. Client-side evaluation is allowed only in the final projection (EF Core 3+ behavior).
3. **EF where it fits, different where tracking leaked in.** Keep EF's names and concepts. Change them only where EF's behavior depends on the tracker.
4. **AOT by construction.** Generated code instead of reflection: no `Reflection.Emit`, no runtime assembly scanning, no dynamic proxies.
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
    [Timestamp] public byte[] RowVersion { get; set; } = [];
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

// PostgreSQL:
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
    .IgnoreQueryFilters("SoftDelete")                   // filters apply to bulk ops too, so lift it to purge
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
| CTX-2 | `services.AddMicroContext<TContext>(o => …)` registers the context (scoped by default), with options and model as singletons. `OnConfiguring` and manual construction without DI also work. | Must |
| CTX-3 | Creating a context instance costs O(1): no model building, no connection opened, no per-instance caches. The model is built once per context type and process. | Must |
| CTX-4 | Outside an explicit transaction, one context instance can run concurrent operations, each on its own pooled connection. (This throws in EF Core.) | Must |
| CTX-5 | Provider configuration accepts a connection string, a `DbDataSource` (e.g. `NpgsqlDataSource`), or an existing `DbConnection`. | Must |
| CTX-6 | `IMicroContextFactory<TContext>` for code without a DI scope (background services, Blazor Server). | Could |

### 8.2 Model and mapping (MAP)

| ID | Requirement | Priority |
|---|---|---|
| MAP-1 | Conventions as in EF: `Id`/`<Type>Id` is the key, the table name comes from the set property (or the type name), the column name equals the property name, and FKs are discovered from `<Navigation>Id`. | Must |
| MAP-2 | BCL DataAnnotations work as-is: `[Key]`, `[Table]`, `[Column]`, `[NotMapped]`, `[DatabaseGenerated]`, `[ForeignKey]`, `[InverseProperty]`, `[Timestamp]`, `[ConcurrencyCheck]`, `[ComplexType]`, `[MaxLength]`, `[Required]`. The EF-only attributes that are needed (`[PrimaryKey]`, `[Keyless]`, `[Precision]`) get EF Micro equivalents with the same names. | Must |
| MAP-3 | Fluent API in `OnModelCreating(ModelBuilder)` and `IEntityTypeConfiguration<T>`, using EF's method names for the in-scope subset: `ToTable`, `ToView`, `HasKey`, `HasNoKey`, `Property`, `HasColumnName`, `HasConversion`, `HasOne/WithMany/HasForeignKey`, `ComplexProperty`, `HasQueryFilter`, `IsRowVersion`, `IsConcurrencyToken`, `Ignore`. The generator discovers configuration classes, so there is no assembly scanning. | Must |
| MAP-4 | Naming conventions built in: as-is (default), snake_case, lowercase, configurable per context. snake_case is the norm on PostgreSQL; EF needs a third-party package for it. | Must |
| MAP-5 | Entity shapes: classes and records, parameterless or parameterized constructors (constructor binding), `init` and `required` members, nullable reference and value types. | Must |
| MAP-6 | Non-public setters, init-only properties and backing fields are set without reflection, through generated `[UnsafeAccessor]`s. | Should |
| MAP-7 | Composite primary keys. | Must |
| MAP-8 | Keyless entities mapped to tables or views. They are read-only, and writes throw. | Should |
| MAP-9 | Type mapping: integral and floating types, `decimal` (configurable precision/scale), `bool`, `string` (length, unicode), `char`, `Guid`, `byte[]`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, and enums (as the underlying number by default), plus nullable versions of all of these. | Must |
| MAP-10 | Key generation: database identity values are read back. Client-generated `Guid` keys use version 7 (`Guid.CreateVersion7()`). | Must |
| MAP-11 | The model is validated on first use, with actionable errors (missing key, unsupported concurrency token, unmapped type, missing FK property). | Must |

### 8.3 Querying (QRY)

| ID | Requirement | Priority |
|---|---|---|
| QRY-1 | `MicroSet<T>` implements `IQueryable<T>`; `await foreach` works through `AsAsyncEnumerable()`. (`MicroSet<T>` deliberately does not implement `IAsyncEnumerable<T>`: with .NET 10's built-in async LINQ that makes every `Where`/`Select` call ambiguous.) A LINQ query becomes one parameterized SQL statement. | Must |
| QRY-2 | Operators: `Where`; `Select` (entity, scalar, anonymous type, DTO/record constructor, member init); `OrderBy/ThenBy` and their `Descending` forms; `Skip`, `Take`, `First(OrDefault)`, `Single(OrDefault)`, `Any`, `All`, `Count`, `LongCount`, `Sum`, `Min`, `Max`, `Average`, `Distinct`; `Contains` (including local collections); `Join`; `GroupJoin` + `SelectMany` + `DefaultIfEmpty` and .NET 10 `LeftJoin`/`RightJoin`; `GroupBy` with an aggregate projection; `?:` and `??`. *Under NativeAOT, anonymous-type and member-init projections and array literals produce compiler-side trim/AOT warnings in the application (they run correctly); constructor projections and captured arrays don't. See the README's NativeAOT notes.* | Must |
| QRY-3 | `Union`, `Concat`, `Intersect`, `Except`; collection projections inside `Select` (`Lines = o.Lines.Select(...).ToList()`). | Should |
| QRY-4 | Member and method translation: string (`Contains`, `StartsWith`, `EndsWith`, `ToUpper/ToLower`, `Trim`, `Length`, `Substring`, `IndexOf`, `Replace`, `IsNullOrEmpty/IsNullOrWhiteSpace`), `Math` (`Abs`, `Round`, `Floor`, `Ceiling`, `Max`, `Min`), date/time members and `Add*`, `Enum.HasFlag`, `MicroFunctions.Like`. The full list is documented per provider. | Must |
| QRY-5 | Async terminal operators with EF's names and a `CancellationToken`: `ToListAsync`, `ToArrayAsync`, `ToDictionaryAsync`, `First(OrDefault)Async`, `Single(OrDefault)Async`, `AnyAsync`, `AllAsync`, `CountAsync`, `LongCountAsync`, `SumAsync`, `MinAsync`, `MaxAsync`, `AverageAsync`. Results can stream through `await foreach`/`AsAsyncEnumerable`, and sync LINQ enumeration works too. | Must |
| QRY-6 | `FindAsync(key)` looks up by primary key and always queries the database (there is no cache to check). | Must |
| QRY-7 | C# null semantics: `==`/`!=` between nullable operands behave like C#, not like SQL three-valued logic. | Must |
| QRY-8 | Untranslatable expressions throw an exception with the failing sub-expression, the reason and a hint. Client evaluation happens only in the final projection. | Must |
| QRY-9 | Captured variables always become parameters. Literals become SQL constants only when they appear literally in the expression. Local collections in `Contains` are parameterized in a way that keeps the plan cache effective. | Must |
| QRY-10 | Translated plans are cached by expression shape, so repeated execution does no translation work. | Must |
| QRY-11 | `ToQueryString()` shows the SQL for a query. | Must |
| QRY-12 | `TagWith("…")` adds a SQL comment to the statement. | Should |

### 8.4 Relationships (REL)

| ID | Requirement | Priority |
|---|---|---|
| REL-1 | One-to-many and one-to-one relationships with reference and collection navigations, configured by convention, attributes or Fluent API. Every relationship needs an **explicit FK property** (no shadow FKs). | Must |
| REL-2 | Navigations work in every query clause. A reference navigation becomes a JOIN (INNER when required, LEFT when optional). A collection navigation becomes a subquery or EXISTS (`Any`, `Count`, `Sum`, …). | Must |
| REL-3 | `Include`/`ThenInclude` load related entities in the same query. Inverse navigations inside the loaded result are connected (each order in `customer.Orders` has `Customer` set to that customer). | Must |
| REL-4 | **Identity resolution per query:** rows with the same key produce a single instance within one query result. No instance is ever shared between two queries. | Must |
| REL-5 | The default is a single query, as in EF. When a query includes 2+ collection navigations, EF Micro logs a warning (and the analyzer flags the call site) suggesting `AsSplitQuery()`. | Must |
| REL-5a | `AsSplitQuery()` loads each collection Include in its own statement to avoid cartesian explosion. | Should |
| REL-6 | Filtered Include: `Where`, `OrderBy`, `Skip` and `Take` inside `Include`. | Should |
| REL-7 | Many-to-many through an explicit join entity (two one-to-many relationships). | Must |

### 8.5 Writing data (WRT)

| ID | Requirement | Priority |
|---|---|---|
| WRT-1 | `InsertAsync(entity)` inserts one row right away and writes store-generated values (identity, defaults, computed columns, rowversion) back into the instance in the same round trip (`OUTPUT` / `RETURNING`). | Must |
| WRT-2 | `InsertRangeAsync(entities)` uses as few batched statements as the provider's parameter limits allow, writes generated values back, and is atomic as a whole. | Must |
| WRT-3 | `UpdateAsync(entity)` updates every mapped, non-generated column of the row matched by primary key (and by concurrency token, if there is one). It throws `MicroConcurrencyException` when 0 rows are affected, as EF does. | Must |
| WRT-4 | `DeleteAsync(entity)` deletes the row matched by key (and token), with the same 0-row rule. | Must |
| WRT-5 | `ExecuteUpdateAsync`/`ExecuteDeleteAsync` work on any query, using the EF Core 10 setter API (values or expressions), and return the number of affected rows. Global query filters apply. | Must |
| WRT-6 | **Writes are shallow:** navigation properties are ignored and FK properties must be set. There is no client-side cascade; cascades defined in the database still run. | Must |
| WRT-7 | On SQL Server tables with triggers, a model flag (`HasTrigger`, as in EF) switches the read-back of generated values to a trigger-safe form. | Must |
| WRT-8 | ~~Sync counterparts~~. Dropped: write APIs are async-only (decision 2026-12-16). | — |
| WRT-9 | Partial update by key: `UpdateAsync(entity, e => new { e.Status, e.Total })` writes only the selected columns. | Could |

### 8.6 Transactions and connections (TX)

| ID | Requirement | Priority |
|---|---|---|
| TX-1 | Outside a transaction, each write call is atomic on its own (multi-statement batches get an implicit transaction). | Must |
| TX-2 | `BeginTransactionAsync(isolationLevel?)`: every operation on that context uses the transaction until commit or rollback. Disposing without a commit rolls back. | Must |
| TX-3 | While a transaction is active, concurrent operations on the same context instance throw a clear error. | Must |
| TX-4 | Interop: `UseTransaction(DbTransaction)` and an existing `DbConnection`, so EF Micro, Dapper and raw ADO.NET can share one connection and transaction. This is also the escape hatch for raw SQL until V2. | Must |
| TX-5 | An ambient `System.Transactions.TransactionScope` is honored (through ADO.NET enlistment). | Should |
| TX-6 | Savepoints. | Could |

### 8.7 Global query filters (FLT)

| ID | Requirement | Priority |
|---|---|---|
| FLT-1 | `HasQueryFilter` per entity type, with multiple **named** filters per entity (EF 10 style). | Must |
| FLT-2 | Filters apply wherever the entity is queried: top level, navigation joins, `Include`, subqueries, `FindAsync`, `ExecuteUpdate`/`ExecuteDelete`. | Must |
| FLT-3 | A filter can reference context members (`e => e.TenantId == TenantId`). The value is taken per context instance and sent as a parameter. | Must |
| FLT-4 | `IgnoreQueryFilters()` turns off all filters, or the named ones. | Must |
| FLT-5 | Filters can opt in to entity-based writes: `HasQueryFilter("Tenant", e => e.TenantId == TenantId, applyToWrites: true)` adds the filter to the WHERE clause of `UpdateAsync`/`DeleteAsync`. A row outside the filter counts as 0 affected rows and throws `MicroConcurrencyException`, which looks the same as a missing row, so it reveals nothing about other tenants. Filters without the flag (e.g. soft delete) don't apply to these writes, as in EF. | Must |
| FLT-6 | Inserts are never constrained by filters. The docs say so prominently: the application sets `TenantId` on new entities. Likewise, an `applyToWrites` filter checks the row *as stored*, so `UpdateAsync` can still change `TenantId` itself; the application must not let callers set it. | Must |

### 8.8 Optimistic concurrency (CON)

Without a tracker there is no "original value", so EF Micro supports only tokens whose expected value is the one currently on the entity.

| ID | Requirement | Priority |
|---|---|---|
| CON-1 | Database-generated tokens: SQL Server `rowversion` (`[Timestamp]`/`IsRowVersion()`) and PostgreSQL `xmin`. Updates and deletes add `AND token = @token`, and updates read the new token back into the entity. | Must |
| CON-2 | Application-managed version counters (`int`/`long` with `[ConcurrencyCheck]`): EF Micro checks the current value and increments it in the same statement. | Must |
| CON-3 | When 0 rows are affected, `MicroConcurrencyException` is thrown with the entity type and key. | Must |
| CON-4 | Model validation rejects concurrency tokens on ordinary business columns, because they would need tracked original values. | Must |

### 8.9 Value objects and converters (VAL)

| ID | Requirement | Priority |
|---|---|---|
| VAL-1 | Complex types (`[ComplexType]` or `ComplexProperty`): a class, record or struct mapped to columns of the owner's table (default column names like `Address_City`), including nested complex types. They are usable in queries (`c.Address.City == "Kraków"`) and in writes. | Must |
| VAL-2 | Optional (nullable) complex types. | Should |
| VAL-3 | Value converters: `HasConversion<TProvider>()`, `HasConversion(to, from)`, reusable `ValueConverter<TModel, TProvider>`, and model-wide conventions (`ConfigureConventions`, e.g. every `Money` property). | Must |
| VAL-4 | Built-in converters: enum ↔ string or number, `Guid` ↔ string or bytes, `bool` ↔ number. | Must |
| VAL-5 | Converted values translate correctly in comparisons, `Contains` and parameters. Strongly typed IDs (`record struct CustomerId(int Value)`) work as keys and FKs. | Must |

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
| DIA-1 | `ILogger` logging of the executed SQL, duration and row count. Parameter values are logged only with `EnableSensitiveDataLogging()`. | Must |
| DIA-2 | `ActivitySource` spans and `Meter` metrics that follow the OpenTelemetry database semantic conventions. | Should |
| DIA-3 | Roslyn analyzers: report whether each call site is precompiled (info), detect untranslatable expressions at build time where possible (warning), surface model errors at build time (warning), and flag 2+ collection Includes in one query (warning, REL-5). *Partial: model errors (EFM1001–1003, 1006, 1008), REL-5 (EFM1004) and two informational checks (EFM1005, EFM1007) exist; precompilation status and untranslatable-expression checks don't. Planned: a warning for query expressions that aren't AOT-clean in NativeAOT apps.* | Should |
| DIA-4 | A command interceptor hook. | Could |

## 9. Non-functional requirements

### Performance and footprint

The targets below are initial values. BenchmarkDotNet measures them against real databases; current results are in [benchmarks.md](benchmarks.md). *Planned, not done: running the benchmarks in CI and failing the build on a regression of more than 10%.*

| Metric | Target |
|---|---|
| Precompiled query, warm (1 row by key; 100-row list) | Mean time ≤ Dapper + 5%; allocations ≤ Dapper |
| Dynamically composed query, warm plan cache | ≤ EF Core 10 `NoTracking` (time and allocations) |
| Cold start (context creation + first query, 100-entity model) | ≥ 5× faster than EF Core 10 without a compiled model |
| `InsertAsync` (1 row) / `InsertRangeAsync` (1,000 rows) | ≤ Dapper + 10% / ≤ EF Core 10 `AddRange` + `SaveChanges` |
| Context instance creation | No model work; allocation-light |
| Package size (core + one provider) | < 1 MB of IL |
| Dependencies | Only the ADO.NET provider and `Microsoft.Extensions.*.Abstractions` (DI, Logging). The SQL Server provider also references `Microsoft.Bcl.Cryptography` directly, to pin a patched version of a SqlClient dependency. |

### Native AOT and trimming

- The library has zero trim/AOT warnings. A reference app publishes with NativeAOT and runs every V1 feature (done for PostgreSQL: `samples/Rarugitu.EfMicro.AotSample`, which suppresses the compiler-side warnings of its own query expressions with justifications).
- Warnings an application can still get are documented with workarounds: anonymous-type and member-init projections (IL2026), array literals in queries (IL3050), the SQL Server client (`Microsoft.Data.SqlClient` is not trim-clean), and `InvariantGlobalization`, which the SQL Server client doesn't support.
- No `Reflection.Emit`, no runtime assembly scanning, no proxies.
- Queries that can't be precompiled still work under AOT, with a documented performance cost, and the analyzer flags them. *Today no query is precompiled: every query is translated at run time on its first execution, and its shaper runs interpreted under AOT. That cost is documented in the README; the analyzer part is not done.*

### Compatibility

- Targets **.NET 10 (LTS)** and is tested on .NET 10 and .NET 11. (.NET 8 and 9 reached end of support in November 2026.)
- Nullable reference types are annotated across the public API.

### Security

- Values are always sent as parameters, and identifiers are always quoted by the provider. EF Micro never builds SQL text from values.
- Parameter values are kept out of logs unless sensitive-data logging is explicitly enabled.

### Quality

- The translation test suite runs on both providers against real databases (Testcontainers).
- The in-scope cases from EF Core's Northwind query tests (MIT-licensed, with attribution) are ported. At least 90% of them must pass on both providers for 1.0. *Not done yet.*

## 10. Architecture principles

This section gives direction only; a separate technical design will cover the details.

- **Three parts:** *Core* (model, LINQ → SQL syntax tree, execution, materialization contracts), *Providers* (dialect, type mapping, rendering the syntax tree to SQL, ADO.NET specifics) and a *Generator* (a Roslyn incremental source generator plus analyzers, shipped inside the core package).
- **At compile time, the generator:**
  - emits per-entity metadata, property accessors, materializers and parameter writers, so the runtime uses no reflection;
  - discovers `IEntityTypeConfiguration<T>` implementations;
  - **precompiles queries** (*not implemented yet*) whose shape is visible at the call site, using C# interceptors. Each one becomes a query plan: a translated syntax tree, parameter extractors and a materializer.
- **Plans don't depend on the dialect.** A plan is rendered to SQL text once per (plan, provider, model) on first execution. That way Fluent API configuration, naming conventions and a provider chosen at runtime still apply to precompiled queries.
- **At runtime:**
  - the model is built once per context type, from the generated metadata plus `OnModelCreating`;
  - a runtime LINQ translator handles dynamically composed queries (conditional `Where` chains across methods), with a plan cache keyed by expression shape;
  - under JIT, projections compile to delegates. Under AOT, entity materialization uses the generated code, and arbitrary projections fall back to an interpreted path.
- The runtime translator is the reference implementation, and the precompiled path must produce identical SQL. The test suite will check this once precompilation exists.

## 11. Behavioral differences from EF Core

These differences go into the migration guide.

| EF Core | EF Micro |
|---|---|
| `Add`/`Update`/`Remove` + `SaveChanges()` | `InsertAsync`/`UpdateAsync`/`DeleteAsync` run immediately. |
| `SaveChanges` writes only the changed columns | `UpdateAsync` writes **all** columns. Use `ExecuteUpdateAsync` for partial updates, and a concurrency token against lost updates. |
| Saving a graph inserts or updates related entities | Writes are shallow. Navigations are ignored, and you set the FKs. |
| Lazy and explicit loading | Not available. Use `Include`, a projection or a second query. |
| Identity map across the context's lifetime | Identity resolution within a single query only. |
| Shadow FKs allowed | An explicit FK property is required. |
| Skip-navigation many-to-many | Use an explicit join entity. |
| `[ConcurrencyCheck]` on any column | Only database-generated tokens or version counters. |
| Context is not thread-safe | Concurrent operations are safe outside a transaction. |
| `Find` may return a tracked instance | `FindAsync` always queries the database. |
| `SaveChanges()` and `SaveChangesAsync()` | Write APIs are async-only. |
| Writes by key ignore global query filters | Same by default; a filter marked `applyToWrites: true` also constrains `UpdateAsync`/`DeleteAsync`. |
| Provider differences leak through, as in EF Core | String comparisons follow the database collation (case-insensitive by default on SQL Server, case-sensitive on PostgreSQL). `NULL` sorts first on SQL Server and last on PostgreSQL for ascending order. `Math.Round` on a midpoint and `DATEADD` truncation follow the database's rules. |
| Ordering comparisons on enums stored as strings compare names | Rejected with a translation error: store the enum as a number or compare for equality. |
| Migrations / `EnsureCreated` / scaffolding | Not available; the schema is managed externally. |
| `FromSql` / `ExecuteSql` | V2. Until then, share the connection with Dapper or ADO.NET (TX-4). |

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

**Status (2026-12-16):** M1–M5 are done. M0 wasn't run as a separate spike: the runtime translator was built first, and interceptor precompilation is still open. M6 is partly done: the analyzers (in part), the NativeAOT sample and published benchmarks exist; precompilation, the Northwind port, CI benchmarks and a separate EF migration guide (beyond §11) don't.

**After 1.0 (candidates, no commitments):** upsert and bulk insert (`SqlBulkCopy`/`COPY`); SQLite and MySQL providers; scaffolding tool; raw SQL and stored procedures (**V2**); skip-navigation many-to-many; JSON columns; TPH inheritance; typed database exceptions (unique/FK violations); retry strategies; connection and materialization interceptors (a command interceptor exists, DIA-4).

## 13. Success metrics

| Metric | Target at 1.0 |
|---|---|
| Performance | All §9 targets met and published with reproducible benchmarks. |
| AOT | The reference API publishes with NativeAOT and zero warnings. |
| Familiarity | A reference app written for EF Core 10 (catalog/orders API) is ported by an EF-experienced developer in under 1 hour, and at least 80% of its query code is unchanged apart from usings and type names. |
| Translation coverage | At least 90% of the in-scope EF Core Northwind query tests pass on both providers. |
| Predictability | Zero silent client evaluations: every unsupported construct throws or produces an analyzer warning. |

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
| Context | `IDbContextFactory` | 🟡 | |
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
| Model | Client `Guid` generation | ✅ | Version 7 |
| Model | Sequences, HiLo | ⏭ | |
| Model | Indexes, check constraints, `HasDefaultValueSql`, comments, `HasData` | ❌ | Migrations-only metadata |
| Query | Core LINQ operators, `LeftJoin` | ✅ | §8.3 |
| Query | Set operations, collection projections | 🟡 | |
| Query | Navigations in queries | ✅ | |
| Query | `Include`/`ThenInclude` | ✅ | |
| Query | Filtered Include, split queries | 🟡 | |
| Query | `AutoInclude` | ⏭ | |
| Query | Lazy loading (proxies), explicit loading | ❌ | |
| Query | Tracking / NoTracking / identity resolution | ↻ | Always no-tracking; per-query identity resolution |
| Query | Client evaluation in the final projection | ✅ | |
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
