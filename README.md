# EF Micro (Entity Framework Micro)

**EF Core's developer experience at Dapper's speed, without SQL strings, Native AOT-ready.**

EF Micro is a lightweight .NET data-access library. You write LINQ against plain C# classes, and EF Micro translates it to SQL and maps rows to objects and back, the way EF Core does. It has **no change tracking and no migrations**: every call runs right away as a SQL statement you can predict.

> **Status: preview (`10.0.0-alpha`).** The V1 feature set is implemented and tested against PostgreSQL 15 and SQL Server 2022 on .NET 10 and 11. The NativeAOT sample runs against both databases in CI, and CI also builds the libraries with the .NET 10 SDK. Not done yet: build-time query precompilation, provider-specific functions (PRV-4) and some analyzers (DIA-3). Cold start (context + first query, 100-entity model) is about 4.2× faster than EF Core 10 without a compiled model, and about 5.3× with ReadyToRun. Details: [implementation status](https://github.com/rarugitu/ef-micro/blob/main/docs/PRD.md#implementation-status). Until the first stable `10.0.0` release, the API may still change.

## Install

```bash
dotnet add package Rarugitu.EfMicro.PostgreSql   # or Rarugitu.EfMicro.SqlServer
```

Each provider package brings the matching `Rarugitu.EfMicro` core package, which includes the source generator. The major version follows .NET: `10.x` targets .NET 10, `11.x` will target .NET 11. Every change on `main` is published as a prerelease such as `10.0.1-alpha.0.3` (`dotnet add package … --prerelease`). See [releasing](https://github.com/rarugitu/ef-micro/blob/main/docs/RELEASING.md).

## Why

| | What you get | What you pay |
|---|---|---|
| **EF Core** | LINQ, mapping, a great developer experience | A stateful change tracker, `SaveChanges` hiding when and which SQL runs, migrations machinery, costly startup, experimental NativeAOT |
| **Dapper** | Speed and transparency | SQL strings in C#: not compile-checked, broken silently by refactoring, tied to one dialect |
| **EF Micro** | EF's LINQ and mapping, Dapper-class speed, NativeAOT | No tracking, no migrations, writes are explicit |

EF Micro is aimed at developers who already use EF Core with `AsNoTracking()` everywhere, at Dapper users who are tired of SQL strings, and at teams whose database schema is managed outside the application.

## A taste of the API

```csharp
using Rarugitu.EfMicro;

public sealed class ShopDb(MicroContextOptions<ShopDb> options) : MicroContext(options)
{
    public MicroSet<Customer> Customers => Set<Customer>();
    public MicroSet<Order> Orders => Set<Order>();
}

// Program.cs
builder.Services.AddMicroContext<ShopDb>(o => o.UseSqlServer(connectionString));
```

Querying looks like EF Core: LINQ, navigations and `Include`, translated to one SQL statement (or one per included collection with `AsSplitQuery()`).

```csharp
var recent = await db.Orders
    .Where(o => o.Customer.Address.Country == "PL" && o.Total > 100m)
    .Include(o => o.Lines)
    .OrderByDescending(o => o.Id)
    .Take(20)
    .ToListAsync(ct);
```

Writing is explicit: every call executes immediately. There is no `SaveChanges`.

```csharp
await db.Orders.InsertAsync(order, ct);      // generated Id and RowVersion are written back
await db.Orders.UpdateAsync(order, ct);      // matched by key and concurrency token
await db.Orders.DeleteAsync(order, ct);

await db.Orders
    .Where(o => o.Status == OrderStatus.Cancelled)
    .ExecuteUpdateAsync(s => s.SetProperty(o => o.IsDeleted, true), ct);
```

## Features

- LINQ translated to parameterized SQL, with C# null semantics. Code that can't be translated fails the build where the analyzer can see it, and throws otherwise. It runs on the client only where you [allow it](https://github.com/rarugitu/ef-micro/blob/main/docs/diagnostics.md#efm1012), with a warning.
- Mapping through conventions, standard DataAnnotations (`[Key]`, `[Table]`, `[Column]`, …) and an EF-style Fluent API.
- Navigations, `Include`/`ThenInclude`, and identity resolution within each query.
- Immediate `InsertAsync`/`UpdateAsync`/`DeleteAsync`, plus set-based `ExecuteUpdateAsync`/`ExecuteDeleteAsync`.
- Global query filters (soft delete, multi-tenancy; see [Query filters](#query-filters)), optimistic concurrency, complex types and value converters.
- Source-generated metadata, property accessors and constructor factories, with low startup cost and trimming and NativeAOT support. Types the generator can't see completely fall back to reflection (analyzers EFM1009, EFM1010). EF Micro has no `Reflection.Emit` code of its own: materializers are expression trees, compiled with `Expression.Compile` under the JIT and interpreted under NativeAOT. Queries are translated at run time and cached by shape; build-time query precompilation is planned. See [NativeAOT notes](#nativeaot-notes).
- Integration with DI, `ILogger` and OpenTelemetry.
- SQL Server 2019+ / Azure SQL and PostgreSQL 15+, on .NET 10 or later. CI tests SQL Server 2022 and PostgreSQL 15; SQL Server 2019 and Azure SQL are supported by design but not tested yet. Very large `Contains` lists use `OPENJSON`, which needs database compatibility level 130 or higher.

## Query filters

Global query filters work as in EF Core, with a few rules that matter for multi-tenancy:

```csharp
public sealed class ShopDb(MicroContextOptions<ShopDb> options, ITenant tenant) : MicroContext(options)
{
    public int TenantId { get; } = tenant.Id;
    public MicroSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>()
            .HasQueryFilter("SoftDelete", o => !o.IsDeleted)
            .HasQueryFilter("Tenant", o => o.TenantId == TenantId, applyToWrites: true);
    }
}
```

- **Values are per context instance.** The model is built once, but a filter that reads a context member (`TenantId` above) uses the value of the context that runs the query, sent as a parameter. This also holds when the filter is written in a configuration class that receives the context (`modelBuilder.ApplyConfiguration(new OrderConfig(this))`) or in a static helper that receives it. A filter that reaches the context through a method, property getter or delegate of another object (`config.CurrentTenant()`), however deep in a captured object, can't be rebound to each instance: building the model fails with an error that says so.
- **Read scoped values through the context.** Only what a filter reads through the context is per instance. Any other value it captures (a local variable, a constructor argument of a configuration class) would stay the first context's, so every later request would use the first request's tenant. That is the build error [EFM1014](docs/diagnostics.md#efm1014); what the build can't see is an error when the model is built:

  ```csharp
  var tenant = _tenant; // a scoped service in a local variable
  modelBuilder.Entity<Order>().HasQueryFilter(o => o.TenantId == tenant.Id);  // error: the first instance's tenant
  modelBuilder.ApplyConfiguration(new OrderConfig(_tenant));                  // error, if its filter uses the argument
  modelBuilder.Entity<Order>().HasQueryFilter(o => o.TenantId == _tenant.Id); // right: a field of the context
  ```

  Constants and static members are fine. For a value that really is the same for every context, such as a setting, write `MicroFilter.Shared(settings.Region)`: it is allowed, with a warning when the model is built.
- **Filters can use queries.** A query captured in `OnModelCreating` or one of the context's sets, written as a property or as `Set<T>()` (`var allowed = Memberships.Where(m => m.UserId == UserId).Select(m => m.TenantId);` then `o => allowed.Contains(o.TenantId)`) becomes a subquery that runs with the executing context's values. Declare such a query as `IQueryable<T>`: one typed `IEnumerable<T>` is a model error.
- **Filters apply to every query of the entity:** top level, navigation joins, `Include`, subqueries, `FindAsync`, `ExecuteUpdateAsync` and `ExecuteDeleteAsync`. A required navigation to a filtered entity is an inner join, so rows whose principal is filtered out are not returned. As in EF Core this happens after paging, so a page can come back short; make the relationship optional if that is not wanted.
- **A filter that queries its own entity** (`o => Orders.Any(x => x.Id == o.ParentId && x.IsPublic)`, or the same through a navigation) is left out inside itself, and only there: the entity's other filters still apply to the inner query. Keep the tenant condition in a named filter of its own. Joined to such a condition with `&&` in one filter, it does not apply to the inner query, so another tenant's row can decide the result.
- **Inserts are never filtered.** Set `TenantId` on new entities yourself.
- **Entity writes are filtered only when you ask.** With `applyToWrites: true`, `UpdateAsync` and `DeleteAsync` add the filter to their WHERE clause, and a row outside it throws `MicroConcurrencyException`, the same as a missing row. The filter checks the row as stored, so `UpdateAsync` can still change `TenantId` itself; don't let callers set it. Filters without the flag (soft delete) don't apply to entity writes.
- **`IgnoreQueryFilters()` applies to the whole query.** `IgnoreQueryFilters()` turns off every filter, and `IgnoreQueryFilters(["SoftDelete"])` the named ones, for every entity type in the query, even when called on a subquery or on one side of `Concat`/`Union`. With tenant filters, `IgnoreQueryFilters()` anywhere in a query removes tenant isolation for the whole query. A name that no entity type in the query has as a filter throws.

## Configuration classes

There is no `ApplyConfigurationsFromAssembly`. The source generator applies each `IEntityTypeConfiguration<T>` class in the context's project, for each entity type the context reaches, before `OnModelCreating` runs; your Fluent API calls in `OnModelCreating` run last and win. When several classes configure one entity type, they run in ordinal order of their full names.

- If the context applies a configuration class to an entity type itself (`modelBuilder.ApplyConfiguration(...)`, in `OnModelCreating`, a base context or a helper in the same project), no class is applied automatically for that entity type in that context. Use this for classes that need arguments, such as `new OrderConfig(this)`.
- A base context's `OnModelCreating` counts only when every override below it calls `base.OnModelCreating(modelBuilder)`. The check is per method, not per execution path: an `ApplyConfiguration` inside one branch of a helper that every context calls counts for all of them.
- An `ApplyConfiguration` call of a class the generator already applied to that entity type for the context does nothing (so a hand application the generator can't see doesn't run it twice); every other call runs, as in EF Core.
- Classes with a constructor that takes parameters are never applied automatically: the application creates them. Classes the generator can't create (abstract, generic, `private`, `protected` or `file`-local, or without a parameterless constructor) must be applied by hand too; analyzer EFM1007 reports the ones you don't apply. A generic context with a `MicroSet<T>` of a type parameter gets warning EFM1011: apply the configurations for those entity types yourself. Classes in other projects are never applied automatically.
- **Derived contexts in another project lose them.** A context that derives from a context in another project (a test project, a module) inherits its sets and `OnModelCreating`, but not the classes applied to it automatically, **including their query filters** (tenant isolation, soft delete). This is the build error EFM1013, which names the classes. Apply them by hand in `OnModelCreating` of the base context, which then also counts for derived contexts that call `base.OnModelCreating(modelBuilder)`, or of the derived one.

## Entity shapes

- **Setters.** Private, protected and `init` setters, get-only auto-properties and backing fields (`_name`, also of a more specific type, such as `List<string> _tags` for `IReadOnlyList<string> Tags`) work, also when declared on a base class (`EntityBase<TKey> { public TKey Id { get; private set; } }`, in the same or another project).
- **Computed properties** with no setter or backing field (`FullName => First + " " + Last`) are not mapped, unless a constructor parameter has the same name. `[NotMapped]` works on properties and on classes.
- **Keys.** A single `int`, `long` or `short` key that is not a foreign key is generated by the database. Inserts never send it, even when the entity holds a value, and write the database's value back. To insert your own key values, mark the key `[DatabaseGenerated(DatabaseGeneratedOption.None)]` or configure `ValueGeneratedNever()`. A single `Guid` key gets a GUID from the client that sorts in insertion order in the database: version 7 on PostgreSQL, SQL Server-ordered on SQL Server.
- **Relationships** need a foreign key property (there are no shadow foreign keys). A property found by naming convention is the foreign key of one relationship only. Configuring a relationship again, from either end, continues the first configuration; the later call wins. A foreign key without a conversion of its own uses the conversion and column type of the key it refers to.
- **Collection navigations** can be `List<T>`, `HashSet<T>`, `Collection<T>`, `ObservableCollection<T>`, arrays or the collection interfaces. `Include` fills a collection it can add to; a read-only or fixed-size one is replaced through its setter, `init` accessor or backing field.
- **Nullability.** A column that returns NULL for a non-nullable property, including a non-nullable `string`, is an error: declare the property nullable.

## Entities in another project

The source generator describes a type completely only in the project that declares it, because other projects see only its public and protected members. When the context lives in another project than its entity types, the context's project gets generated accessors for the members it can see, and EF Micro uses reflection for the rest (constructors, private setters and backing fields). That works, but with trimming or NativeAOT it relies on the members the trimmer keeps. Analyzer EFM1010 reports these types. For complete generated code, reference `Rarugitu.EfMicro` in the project that declares the entity types and declare a context there that reaches them (a package reference alone generates nothing).

## NativeAOT notes

EF Micro's own code produces no trim or AOT warnings: the AOT sample (`samples/Rarugitu.EfMicro.AotSample`) publishes with warnings as errors and runs against PostgreSQL and SQL Server in CI. Your application can still get warnings or errors from these, which are .NET or upstream limitations, not EF Micro bugs:

| What you write | What happens with `PublishAot` | What to do |
|---|---|---|
| Anonymous-type projections: `Select(p => new { p.Title, p.Likes })` | **IL2026** at the call site: the C# compiler builds the expression tree with `Expression.New(…, MemberInfo[])`, which is marked unsafe for trimming. The query works at run time. | Project into a constructor: `Select(p => new PostRow(p.Title, p.Likes))` with `record PostRow(string Title, int Likes)` is warning-free. Or suppress IL2026 on that method with `[UnconditionalSuppressMessage]`. |
| Object-initializer projections: `Select(p => new Row { Title = p.Title })` | **IL2026** (`Expression.Bind`). The query works at run time. | Same as above: a constructor projection, or a suppression. |
| Array literals in a query: `Where(p => new[] { "a", "b" }.Contains(p.Title))` | **IL3050** (`Expression.NewArrayInit`). The query works at run time. | Move the array into a variable outside the query: `var titles = new[] { "a", "b" }; … Where(p => titles.Contains(p.Title))` is warning-free. |
| The SQL Server provider | **IL2104 / IL3053** from `Microsoft.Data.SqlClient` and `System.Configuration.ConfigurationManager`, which are not trim-clean (one summary per assembly; with `TrimmerSingleWarn=false`, the individual IL2026, IL2057, IL3050 and others). The AOT sample's SQL Server build passes against SQL Server in CI. | If you build with warnings as errors, exempt these upstream warnings, as the sample's SQL Server build does with `<NoWarn>$(NoWarn);IL2104;IL3053</NoWarn>`. These codes are only the per-assembly summaries of package assemblies: warnings in your own project and its project references are still reported one by one. The PostgreSQL provider (Npgsql) has none. |
| A collection of an enum or of your own struct in the projection of a query expression built at run time (with `Expression` APIs or a dynamic LINQ library, not written as a lambda in your code) | Fails at run time with an error that names `GeneratedCodeRegistry.RegisterCollectionElement<T>()`. The generator registers the element types of query expressions in your code; common value types (`int`, `long`, `decimal`, `Guid`, `DateTime`, `DateOnly`, …, and their nullable forms) always work. | Call `GeneratedCodeRegistry.RegisterCollectionElement<OrderStatus>()` at startup, or project the elements into a class. |
| A collection of an enum or struct nested in a generic type (`Repo<T>.Row`) or marked `[Obsolete(error: true)]`, in any query | Fails at run time like the row above: generated code can't name such types, so the generator doesn't register them. | Project the elements into a class, or register a closed type (`Repo<int>.Row`) yourself. |
| `<InvariantGlobalization>true</InvariantGlobalization>` with SQL Server | `Microsoft.Data.SqlClient` throws `NotSupportedException` when opening a connection. | Keep `InvariantGlobalization` off in SQL Server apps (and install ICU in the container image). PostgreSQL apps can turn it on. |

Under NativeAOT, a query is translated the first time each query shape runs and its materializer runs interpreted, so first executions are slower than with the JIT. Build-time precompilation would remove this; it is planned, not built.

## Not in scope

These are left out on purpose:

- Change tracking, `SaveChanges`, lazy loading, graph saves.
- Migrations, `EnsureCreated`, scaffolding. The schema is managed elsewhere, e.g. with SQL projects, DbUp or Flyway.
- Raw SQL and stored procedures, which are planned for V2. Until then, EF Micro can share a connection and transaction with Dapper or ADO.NET.

See the [differences from EF Core](https://github.com/rarugitu/ef-micro/blob/main/docs/PRD.md#11-behavioral-differences-from-ef-core) before porting code.

## Packages

| Package | Purpose |
|---|---|
| `Rarugitu.EfMicro` | Core library, source generator and analyzers (installed automatically with a provider) |
| `Rarugitu.EfMicro.SqlServer` | SQL Server and Azure SQL provider (Microsoft.Data.SqlClient 6.1.x) |
| `Rarugitu.EfMicro.PostgreSql` | PostgreSQL provider (Npgsql 10.0.x) |

The driver majors are the ones EF Core 10 uses, so an app that also references EF Core gets one driver version. They change with the .NET major, like the packages.

## Documentation

- [Product requirements (V1)](https://github.com/rarugitu/ef-micro/blob/main/docs/PRD.md): scope, requirements, architecture principles, release plan, and an EF Core feature-by-feature comparison.
- [Migrating from EF Core](https://github.com/rarugitu/ef-micro/blob/main/docs/migrating-from-ef-core.md): API mapping, what isn't supported, and behavior differences.
- [Providers](https://github.com/rarugitu/ef-micro/blob/main/docs/providers.md): translated members and operators per provider, store types, and provider limits.
- [Architecture](https://github.com/rarugitu/ef-micro/blob/main/docs/ARCHITECTURE.md): how the implementation is organized.
- [Benchmarks](https://github.com/rarugitu/ef-micro/blob/main/docs/benchmarks.md): numbers against Dapper, EF Core 10 and linq2db with the PRD targets, re-run after the review fixes (every target met; precompiled queries not built yet). Cold start: about 4.2× faster than EF Core 10 without a compiled model (114 ms vs 483 ms, where Npgsql alone takes 70 ms), about 5.3× with ReadyToRun.
- [Diagnostics](https://github.com/rarugitu/ef-micro/blob/main/docs/diagnostics.md): the EFM10xx build-time diagnostics, and runtime errors and warnings.
- [Releasing](https://github.com/rarugitu/ef-micro/blob/main/docs/RELEASING.md): versioning and how packages reach nuget.org.

## Building and testing

```bash
dotnet build EfMicro.slnx -c Release          # warnings are errors
dotnet test -c Release                        # needs Docker (Testcontainers); PostgreSQL always runs
EFMICRO_SQLSERVER=1 dotnet test -c Release    # also SQL Server (x64 Docker host)
```

The NativeAOT sample (`samples/Rarugitu.EfMicro.AotSample`) is built for PostgreSQL by default, or for SQL Server with `-p:SampleProvider=SqlServer`. It replaces an `aot_sample` schema in the database named by `EFMICRO_PG_CONNECTION` or `EFMICRO_SQLSERVER_CONNECTION`:

```bash
dotnet publish samples/Rarugitu.EfMicro.AotSample -c Release -r linux-x64 -o artifacts/aot-pg
EFMICRO_PG_CONNECTION="Host=...;Username=...;Password=...;Database=..." artifacts/aot-pg/Rarugitu.EfMicro.AotSample
dotnet publish samples/Rarugitu.EfMicro.AotSample -c Release -r linux-x64 -p:SampleProvider=SqlServer -o artifacts/aot-sqlserver
EFMICRO_SQLSERVER_CONNECTION="Server=...;Database=...;User ID=...;Password=...;TrustServerCertificate=True" artifacts/aot-sqlserver/Rarugitu.EfMicro.AotSample
```

## License and affiliation

[MIT](LICENSE). The tests in `tests/Rarugitu.EfMicro.NorthwindTests/Ported` come from [EF Core](https://github.com/dotnet/efcore) (MIT, © .NET Foundation and Contributors). EF Micro is an independent project. It is not affiliated with, endorsed by, or sponsored by Microsoft or the Entity Framework team.
