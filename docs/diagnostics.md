# EF Micro diagnostics

The `Rarugitu.EfMicro` package ships Roslyn analyzers next to the source generator (PRD DIA-3). They catch at build time what would otherwise fail when the model is built or a query runs. The model checks (EFM1001–EFM1003, EFM1006, EFM1008) run when the compilation completes (full builds and solution-wide analysis), and they use the same conventions as the runtime model builder. They skip anything configured with the Fluent API in a way they can't follow. A warning therefore means the model build would fail, and no warning doesn't prove it will succeed.

Change the severity in `.editorconfig` as usual, for example `dotnet_diagnostic.EFM1004.severity = error`.

| ID | Severity | Title |
|---|---|---|
| [EFM1001](#efm1001) | Warning | Entity type has no primary key |
| [EFM1002](#efm1002) | Warning | Relationship has no explicit foreign key property |
| [EFM1003](#efm1003) | Warning | Concurrency token on an ordinary business column |
| [EFM1004](#efm1004) | Warning | Several collection navigations are included in one query |
| [EFM1005](#efm1005) | Info | Database function called outside a query |
| [EFM1006](#efm1006) | Warning | Composite key declared with several `[Key]` attributes |
| [EFM1007](#efm1007) | Info | Entity type configuration cannot be applied automatically |
| [EFM1008](#efm1008) | Warning | Many-to-many relationship without a join entity |

## EFM1001

**Entity type has no primary key** (MAP-1, MAP-8).

Every entity type needs a primary key. By convention, the key is a property named `Id` or `<Type>Id`. Otherwise, configure one with `[Key]`, `[PrimaryKey(...)]` or `HasKey(...)`, or declare the type keyless with `[Keyless]` or `HasNoKey()`. Keyless types are read-only.

```csharp
public class AuditEntry { public DateTime At { get; set; } }   // EFM1001

[Keyless] public class AuditEntry { public DateTime At { get; set; } }   // fixed: a read-only view or table
```

The analyzer checks the types of `MicroSet<T>` properties, of `modelBuilder.Entity<T>()` calls and of `IEntityTypeConfiguration<T>` classes.

## EFM1002

**Relationship has no explicit foreign key property** (REL-1).

EF Micro has no change tracker, so it can't maintain shadow foreign keys. Every relationship needs an FK property on the dependent entity. The FK is found by convention, the same way as at run time: `<Navigation><Key>`, `<Navigation>Id`, `<Principal><Key>`, `<Principal>Id`. You can also set it with `[ForeignKey]` or `HasForeignKey`.

```csharp
public class Order
{
    public int Id { get; set; }
    public Customer? Customer { get; set; }   // EFM1002: add 'CustomerId'
}
```

## EFM1003

**Concurrency token on an ordinary business column** (CON-4).

Without a tracker there is no original value to compare, so EF Micro supports only two kinds of concurrency token:

- database-generated tokens: `[Timestamp]`/`IsRowVersion()` (SQL Server `rowversion`, PostgreSQL `xmin`), or `[DatabaseGenerated(Computed)]`/`ValueGeneratedOnAddOrUpdate()`
- `int`/`long` version counters: `[ConcurrencyCheck]` or `IsConcurrencyToken()` on an `int` or `long` property. EF Micro checks the counter and increments it in the same statement.

`[ConcurrencyCheck]` or `IsConcurrencyToken()` on any other column (a name, a price, a date) is reported.

## EFM1004

**Several collection navigations are included in one query** (REL-5).

Like EF Core, EF Micro loads a query with Includes in a single SQL statement by default. When the query includes two or more collection navigations, either side by side (`Include(c => c.Orders).Include(c => c.Notes)`) or nested (`Include(c => c.Orders).ThenInclude(o => o.Lines)`), each root row comes back once for every combination of its children. This is the cartesian explosion.

- Add `AsSplitQuery()` to load each collection in its own statement (REL-5a).
- Add `AsSingleQuery()` to keep the single statement deliberately. This also silences the runtime warning.

The analyzer follows one fluent chain. A query that is composed across several statements (`q = q.Include(...)`) is checked only at run time, through the logged warning.

## EFM1005

**Database function called outside a query** (QRY-4).

`MicroFunctions.Like` exists only to be translated to SQL `LIKE`. Calling it directly, or from a delegate (for example LINQ to Objects on a `List<T>`), throws `InvalidOperationException`. Use it inside a lambda that becomes an expression tree, such as `db.Items.Where(i => MicroFunctions.Like(i.Name, "a%"))` or query syntax over a `MicroSet<T>`.

## EFM1006

**Composite key declared with several `[Key]` attributes** (MAP-7).

`[Key]` on several properties doesn't define the order of the key columns. Like EF Core, EF Micro rejects it. Use `[PrimaryKey(nameof(A), nameof(B))]` on the class, or `HasKey(e => new { e.A, e.B })`.

## EFM1007

**Entity type configuration cannot be applied automatically** (MAP-3).

The source generator replaces `ApplyConfigurationsFromAssembly`. Before `OnModelCreating` runs, it applies every `IEntityTypeConfiguration<T>` class in the context's assembly whose entity type the context reaches. Fluent API calls in `OnModelCreating` therefore win. The generator can only do this when the class:

- is not abstract or generic,
- is accessible to other types in the assembly (not a `private` or `protected` nested class), and
- has a parameterless constructor (any accessibility).

Apply other configuration classes yourself with `modelBuilder.ApplyConfiguration(new MyConfiguration(...))`. When a context applies a configuration itself with `ApplyConfiguration(new X())`, the generator doesn't apply that class a second time.

Configuration classes are discovered only in the assembly that declares the context. Apply configurations from other assemblies explicitly.

## EFM1008

**Many-to-many relationship without a join entity** (REL-7).

EF Micro has no skip navigations. Two collection navigations that point at each other (`Course.Students` and `Student.Courses`) can't be mapped. Map an explicit join entity, such as `Enrollment` with `CourseId` and `StudentId`, with two one-to-many relationships.
