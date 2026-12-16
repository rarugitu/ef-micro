# EF Micro (Entity Framework Micro)

**EF Core's developer experience at Dapper's speed, without SQL strings, Native AOT-ready.**

EF Micro is a lightweight .NET data-access library. You write LINQ against plain C# classes, and EF Micro translates it to SQL and maps rows to objects and back, the way EF Core does. It has **no change tracking and no migrations**: every call runs right away as a SQL statement you can predict.

> **Status: V1 implemented, not yet released.** The code for every V1 requirement in the [product requirements document](docs/PRD.md) is on the `feature/v1-implementation` branch, tested against PostgreSQL and SQL Server on .NET 10 and 11, and checked with NativeAOT. Nothing is on NuGet yet, and the API may still change before 1.0.

## Why

| | What you get | What you pay |
|---|---|---|
| **EF Core** | LINQ, mapping, a great developer experience | A stateful change tracker, `SaveChanges` hiding when and which SQL runs, migrations machinery, costly startup, experimental NativeAOT |
| **Dapper** | Speed and transparency | SQL strings in C#: not compile-checked, broken silently by refactoring, tied to one dialect |
| **EF Micro** | EF's LINQ and mapping, Dapper-class speed, NativeAOT | No tracking, no migrations, writes are explicit |

EF Micro is aimed at developers who already use EF Core with `AsNoTracking()` everywhere, at Dapper users who are tired of SQL strings, and at teams whose database schema is managed outside the application.

## A taste of the planned API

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

Querying looks like EF Core: LINQ, navigations and `Include`, all translated to a single SQL statement.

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

## Planned for V1

- LINQ translated to parameterized SQL, with C# null semantics, and clear errors for anything that can't be translated (no silent client-side evaluation).
- Mapping through conventions, standard DataAnnotations (`[Key]`, `[Table]`, `[Column]`, …) and an EF-style Fluent API.
- Navigations, `Include`/`ThenInclude`, and identity resolution within each query.
- Immediate `InsertAsync`/`UpdateAsync`/`DeleteAsync`, plus set-based `ExecuteUpdateAsync`/`ExecuteDeleteAsync`.
- Global query filters (soft delete, multi-tenancy), optimistic concurrency, complex types and value converters.
- Source-generated mapping and precompiled queries, so the library is NativeAOT- and trimming-safe with near-zero startup cost.
- Integration with DI, `ILogger` and OpenTelemetry.
- SQL Server 2019+/Azure SQL and PostgreSQL 15+, on .NET 10 or later.

## Not in scope

These are left out on purpose:

- Change tracking, `SaveChanges`, lazy loading, graph saves.
- Migrations, `EnsureCreated`, scaffolding. The schema is managed elsewhere, e.g. with SQL projects, DbUp or Flyway.
- Raw SQL and stored procedures, which are planned for V2. Until then, EF Micro can share a connection and transaction with Dapper or ADO.NET.

See the [differences from EF Core](docs/PRD.md#11-behavioral-differences-from-ef-core) before porting code.

## Packages (planned)

| Package | Purpose |
|---|---|
| `Rarugitu.EfMicro` | Core library, source generator and analyzers |
| `Rarugitu.EfMicro.SqlServer` | SQL Server and Azure SQL provider |
| `Rarugitu.EfMicro.PostgreSql` | PostgreSQL provider (Npgsql) |

## Documentation

- [Product requirements (V1)](docs/PRD.md): scope, requirements, architecture principles, release plan, and an EF Core feature-by-feature comparison.
- [Architecture](docs/ARCHITECTURE.md): how the implementation is organized.
- [Benchmarks](docs/benchmarks.md): current numbers against Dapper, EF Core 10 and linq2db, with the PRD targets.
- [Analyzer diagnostics](docs/diagnostics.md): the EFM10xx build-time warnings.

## Building and testing

```bash
dotnet build EfMicro.slnx -c Release          # warnings are errors
dotnet test -c Release                        # needs Docker (Testcontainers); PostgreSQL always runs
EFMICRO_SQLSERVER=1 dotnet test -c Release    # also SQL Server (x64 Docker host)
```

## License and affiliation

[MIT](LICENSE). EF Micro is an independent project. It is not affiliated with, endorsed by, or sponsored by Microsoft or the Entity Framework team.
