# EF Micro (Entity Framework Micro)

**EF Core's developer experience at Dapper's speed, without SQL strings, Native AOT-ready.**

EF Micro is a lightweight .NET data-access library. You write LINQ against plain C# classes, and EF Micro translates it to SQL and maps rows to objects and back, the way EF Core does. It has **no change tracking and no migrations**: every call runs right away as a SQL statement you can predict.

> **Status: preview (`10.0.0-alpha`).** The V1 feature set is implemented and tested against PostgreSQL 15 and SQL Server 2022 on .NET 10 and 11, including NativeAOT builds. Not done yet: build-time query precompilation, provider-specific functions (PRV-4) and some analyzers (DIA-3). The cold-start target is not met yet (4× faster than EF Core; the target is 5×). Details: [implementation status](https://github.com/rarugitu/ef-micro/blob/main/docs/PRD.md#implementation-status). Until the first stable `10.0.0` release, the API may still change.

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

- LINQ translated to parameterized SQL, with C# null semantics, and clear errors for anything that can't be translated (no silent client-side evaluation).
- Mapping through conventions, standard DataAnnotations (`[Key]`, `[Table]`, `[Column]`, …) and an EF-style Fluent API.
- Navigations, `Include`/`ThenInclude`, and identity resolution within each query.
- Immediate `InsertAsync`/`UpdateAsync`/`DeleteAsync`, plus set-based `ExecuteUpdateAsync`/`ExecuteDeleteAsync`.
- Global query filters (soft delete, multi-tenancy), optimistic concurrency, complex types and value converters.
- Source-generated mapping (no runtime reflection or `Reflection.Emit`): the library is trimming- and NativeAOT-safe, with low startup cost. Queries are translated at run time and cached by shape; build-time query precompilation is planned. See [NativeAOT notes](#nativeaot-notes).
- Integration with DI, `ILogger` and OpenTelemetry.
- SQL Server 2019+ / Azure SQL and PostgreSQL 15+, on .NET 10 or later. CI tests SQL Server 2022 and PostgreSQL 15; SQL Server 2019 and Azure SQL are supported by design but not tested yet. Very large `Contains` lists use `OPENJSON`, which needs database compatibility level 130 or higher.

## NativeAOT notes

EF Micro itself has no trim or AOT warnings: its mapping code is source-generated. Your application can still get warnings or errors from these, which are .NET or upstream limitations, not EF Micro bugs:

| What you write | What happens with `PublishAot` | What to do |
|---|---|---|
| Anonymous-type projections: `Select(p => new { p.Title, p.Likes })` | **IL2026** at the call site: the C# compiler builds the expression tree with `Expression.New(…, MemberInfo[])`, which is marked unsafe for trimming. The query works at run time. | Project into a constructor: `Select(p => new PostRow(p.Title, p.Likes))` with `record PostRow(string Title, int Likes)` is warning-free. Or suppress IL2026 on that method with `[UnconditionalSuppressMessage]`. |
| Object-initializer projections: `Select(p => new Row { Title = p.Title })` | **IL2026** (`Expression.Bind`). The query works at run time. | Same as above: a constructor projection, or a suppression. |
| Array literals in a query: `Where(p => new[] { "a", "b" }.Contains(p.Title))` | **IL3050** (`Expression.NewArrayInit`). The query works at run time. | Move the array into a variable outside the query: `var titles = new[] { "a", "b" }; … Where(p => titles.Contains(p.Title))` is warning-free. |
| The SQL Server provider | **IL2104 / IL2026 / IL3053** from `Microsoft.Data.SqlClient` and `System.Configuration.ConfigurationManager`, which are not trim-clean. EF Micro's queries and writes work in the AOT binary (tested on SQL Server 2022). | If you build with warnings as errors, exempt these upstream warnings. The PostgreSQL provider (Npgsql) has none. |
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
| `Rarugitu.EfMicro.SqlServer` | SQL Server and Azure SQL provider |
| `Rarugitu.EfMicro.PostgreSql` | PostgreSQL provider (Npgsql) |

## Documentation

- [Product requirements (V1)](https://github.com/rarugitu/ef-micro/blob/main/docs/PRD.md): scope, requirements, architecture principles, release plan, and an EF Core feature-by-feature comparison.
- [Architecture](https://github.com/rarugitu/ef-micro/blob/main/docs/ARCHITECTURE.md): how the implementation is organized.
- [Benchmarks](https://github.com/rarugitu/ef-micro/blob/main/docs/benchmarks.md): current numbers against Dapper, EF Core 10 and linq2db, with the PRD targets.
- [Analyzer diagnostics](https://github.com/rarugitu/ef-micro/blob/main/docs/diagnostics.md): the EFM10xx build-time warnings.
- [Releasing](https://github.com/rarugitu/ef-micro/blob/main/docs/RELEASING.md): versioning and how packages reach nuget.org.

## Building and testing

```bash
dotnet build EfMicro.slnx -c Release          # warnings are errors
dotnet test -c Release                        # needs Docker (Testcontainers); PostgreSQL always runs
EFMICRO_SQLSERVER=1 dotnet test -c Release    # also SQL Server (x64 Docker host)
```

## License and affiliation

[MIT](LICENSE). EF Micro is an independent project. It is not affiliated with, endorsed by, or sponsored by Microsoft or the Entity Framework team.
