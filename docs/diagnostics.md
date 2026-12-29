# EF Micro diagnostics

The `Rarugitu.EfMicro` package ships Roslyn analyzers next to the source generator (PRD DIA-3). They catch at build time what would otherwise fail when the model is built or a query runs. The model and generator checks (EFM1001–EFM1003, EFM1006–EFM1011, EFM1013, EFM1014) run when the compilation completes (full builds and solution-wide analysis), and the model checks use the same conventions as the runtime model builder. Fluent configuration on a generic `EntityTypeBuilder<T>` (a generic base configuration class, a generic extension method, a generic helper) is followed to the type arguments the code passes for `T`. The checks skip anything configured with the Fluent API in a way they can't follow: if a type parameter used in key or ignore configuration has no type argument the analyzer can see, the model checks are skipped for the compilation; if one used in relationship configuration has none, the relationship checks (EFM1002, EFM1008) are skipped; and if a relationship's `HasOne`/`HasMany` call can't be followed (a builder held in a parameter or field, a navigation that isn't a simple lambda or string), the relationship checks are skipped for both entity types. A warning therefore means the model build would fail, and no warning doesn't prove it will succeed.

Change the severity in `.editorconfig` as usual, for example `dotnet_diagnostic.EFM1004.severity = error`.

| ID | Severity | Title |
|---|---|---|
| [EFM1001](#efm1001) | Warning | Entity type has no primary key |
| [EFM1002](#efm1002) | Warning | Relationship has no explicit foreign key property |
| [EFM1003](#efm1003) | Warning | Concurrency token on an ordinary business column |
| [EFM1004](#efm1004) | Warning | Several collection navigations are included in one query |
| [EFM1005](#efm1005) | Info | Database function called outside a query |
| [EFM1006](#efm1006) | Warning | Composite key declared with several `[Key]` attributes |
| [EFM1007](#efm1007) | Info | Entity type configuration is not applied automatically |
| [EFM1008](#efm1008) | Warning | Many-to-many relationship without a join entity |
| [EFM1009](#efm1009) | Info | Type is mapped by reflection |
| [EFM1010](#efm1010) | Info | Type from another assembly is mapped partly by reflection |
| [EFM1011](#efm1011) | Warning | Configuration classes are not applied to entity types bound to a context's type parameter |
| [EFM1012](#efm1012) | Error | Query runs code on the client |
| [EFM1013](#efm1013) | Error | Configuration classes of a base context in another assembly are not applied |
| [EFM1014](#efm1014) | Error | Query filter captures a value |

Errors and warnings that appear only at run time are listed in [Runtime errors and warnings](#runtime-errors-and-warnings).

## EFM1001

**Entity type has no primary key** (MAP-1, MAP-8).

Every entity type needs a primary key. By convention, the key is a property named `Id` or `<Type>Id`. Otherwise, configure one with `[Key]`, `[PrimaryKey(...)]` or `HasKey(...)`, or declare the type keyless with `[Keyless]` or `HasNoKey()`. Keyless types are read-only.

```csharp
public class AuditEntry { public DateTime At { get; set; } }   // EFM1001

[Keyless] public class AuditEntry { public DateTime At { get; set; } }   // fixed: a read-only view or table
```

The analyzer checks the types of `MicroSet<T>` properties, of `modelBuilder.Entity<T>()` calls and of `IEntityTypeConfiguration<T>` classes. A key configured in a generic base configuration class or a generic helper counts for the entity types the code passes to it.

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

At run time, an FK property found by convention serves one relationship only: with `Customer` and `Payer` both pointing at `Customer`, the second needs its own `PayerId` (or `HasForeignKey`).

## EFM1003

**Concurrency token on an ordinary business column** (CON-4).

Without a tracker there is no original value to compare, so EF Micro supports only two kinds of concurrency token:

- database-generated tokens: `[Timestamp]`/`IsRowVersion()` (SQL Server `rowversion`, PostgreSQL `xmin`), or `[DatabaseGenerated(Computed)]`/`ValueGeneratedOnAddOrUpdate()`
- `int`/`long` version counters: `[ConcurrencyCheck]` or `IsConcurrencyToken()` on an `int` or `long` property. EF Micro checks the counter and increments it in the same statement.

`[ConcurrencyCheck]` or `IsConcurrencyToken()` on any other column (a name, a price, a date) is reported. The token and the store-generated configuration are checked together, wherever they are: a fluent `IsConcurrencyToken()` on a `[Timestamp]` or `[DatabaseGenerated(Computed)]` property, or a `[ConcurrencyCheck]` property made `ValueGeneratedOnAddOrUpdate()` in another statement, is not reported. The message names the property (`Item.Name`). A `PropertyBuilder` held in a local variable is followed to its `Property(...)` call; one the analyzer can't tie to a single property (a parameter, a field) is not reported.

## EFM1004

**Several collection navigations are included in one query** (REL-5).

Like EF Core, EF Micro loads a query with Includes in a single SQL statement by default. When the query includes two or more collection navigations, either side by side (`Include(c => c.Orders).Include(c => c.Notes)`) or nested (`Include(c => c.Orders).ThenInclude(o => o.Lines)`), each root row comes back once for every combination of its children. This is the cartesian explosion.

- Add `AsSplitQuery()` to load each collection in its own statement (REL-5a).
- Add `AsSingleQuery()` to keep the single statement deliberately. This also silences the runtime warning.

The analyzer reports a query only when it is built and run in one expression (ending in an executing operator such as `ToListAsync` or `Count`, a `foreach`, or passed on as a plain `IEnumerable`). A query stored in a variable, returned, or passed on as an `IQueryable` is not reported, because `AsSplitQuery()` or `AsSingleQuery()` can still be applied to it; such queries are checked only at run time. The same collection included twice (with different lambda parameter names, or once with a filter) counts once.

The runtime warning (event ID 20504, `Rarugitu.EfMicro.Query.MultipleCollectionIncludeWarning`) is logged when the query is run without `AsSplitQuery()` or `AsSingleQuery()`, once per query shape and logger factory, not on every execution.

## EFM1005

**Database function called outside a query** (QRY-4).

`MicroFunctions.Like` exists only to be translated to SQL `LIKE`. Calling it directly, or from a delegate (for example LINQ to Objects on a `List<T>`), throws `InvalidOperationException`. Use it inside a lambda that becomes an expression tree, such as `db.Items.Where(i => MicroFunctions.Like(i.Name, "a%"))` or query syntax over a `MicroSet<T>`.

## EFM1006

**Composite key declared with several `[Key]` attributes** (MAP-7).

`[Key]` on several properties doesn't define the order of the key columns. Like EF Core, EF Micro rejects it. Use `[PrimaryKey(nameof(A), nameof(B))]` on the class, or `HasKey(e => new { e.A, e.B })`.

## EFM1007

**Entity type configuration is not applied automatically** (MAP-3).

The source generator replaces `ApplyConfigurationsFromAssembly`. For each context and each entity type the context reaches, it applies the `IEntityTypeConfiguration<T>` classes for that type declared in the context's assembly, before `OnModelCreating` runs:

- **Order.** When several classes configure one entity type, they are applied in ordinal order of their fully qualified names (`Ns.AConfig` before `Ns.BConfig`); where they conflict, the last one wins. Fluent API calls in `OnModelCreating` run after all of them and win.
- **Classes applied by hand.** When the context configures an entity type with a configuration class itself, no class is applied automatically for that entity type in that context (other contexts are not affected). The generator recognizes `modelBuilder.ApplyConfiguration(x)` with any argument (`new X()`, a variable, a field, a factory method) and a direct `x.Configure(modelBuilder.Entity<T>())`, in the context, its base contexts, and helper or extension methods in the same project that receive the `ModelBuilder` or an `EntityTypeBuilder<T>` (up to 3 calls deep). A base context's `OnModelCreating` counts only when every override below it calls `base.OnModelCreating(...)`. The check reads each method as a whole, not per execution path: an `ApplyConfiguration` in one branch of a helper that every context calls (`if (archive) b.ApplyConfiguration(new ArchiveConfig())`) counts as a hand application for every context that calls the helper, so none of them gets the automatic classes for that entity type.
- **Repeats of automatic applications.** `ModelBuilder.ApplyConfiguration` skips a call only when the generated code already applied that class to that entity type for the context. So when the context applies an automatically applied class in a form the generator can't follow (a delegate, a method in another assembly, more than 3 calls deep), `Configure` doesn't run twice; but the other automatic classes for that entity type still apply. A hidden direct `x.Configure(builder)` call of an automatically applied class does run it a second time. Every other application runs, as in EF Core, including the same class twice or two instances with different constructor arguments. Apply configurations in `OnModelCreating`, or in helpers in the same project, to keep the rule exact.

The generator can only apply a class when it:

- is not abstract or generic,
- is accessible to other types in the assembly (not a `private` or `protected` nested class) and not `file`-local,
- has a parameterless constructor (any accessibility), and
- has no constructor with parameters (a primary constructor counts; a record's copy constructor doesn't). Such a class is meant to be created by the application, which passes the arguments.

EFM1007 reports such a class only when the assembly doesn't create or apply it anywhere (no `new X(...)`, no `ApplyConfiguration` with an `X`, no `Configure` call on an `X`); once it does, the diagnostic disappears. Apply these classes yourself with `modelBuilder.ApplyConfiguration(new MyConfiguration(...))`.

Configuration classes are discovered only in the assembly that declares the context. Apply configurations from other assemblies explicitly. This also holds for a context that derives from a context in another assembly: it doesn't get the classes applied to its base context, query filters included ([EFM1013](#efm1013)).

## EFM1008

**Many-to-many relationship without a join entity** (REL-7).

EF Micro has no skip navigations. Two collection navigations that point at each other (`Course.Students` and `Student.Courses`) can't be mapped. Map an explicit join entity, such as `Enrollment` with `CourseId` and `StudentId`, with two one-to-many relationships.

Navigations paired with `HasOne/HasMany(...).WithOne/WithMany(...)` use the inverse given there (or none, for `WithOne()`), so two one-to-many relationships in opposite directions are not reported.

## EFM1009

**Type is mapped by reflection** (Info).

Generated code lives in its own files, so it can only name types those files can see. The generator reports each context and each reachable entity or complex type it can't name, with the reason:

- a `file`-local type, or a type nested in one,
- a `private` or `protected` nested type,
- a type marked `[Obsolete(..., error: true)]`.

EF Micro maps such types by reflection, without generated accessors or constructors. They work, but start more slowly, and with trimming they rely on the `[DynamicDependency]` preservation stub the generator emits. A `file`-local context still gets its configuration classes applied; a `file`-local configuration class is not applied automatically (EFM1007). To get generated code, make the type `internal` or `public`.

## EFM1010

**Type from another assembly is mapped partly by reflection** (Info).

The generator describes a type completely only in the assembly that declares it: another project sees only its public and protected members. When a context reaches a class from another assembly that has no EF Micro generated code of its own, the context's project gets generated accessors for the visible members, and EF Micro uses reflection for constructors and for members whose setter or backing field is private. That works under the JIT; with trimming it relies on the members kept for the entity types.

To get complete generated code, reference `Rarugitu.EfMicro` in the project that declares the type and declare a context there that reaches it (a package reference alone generates nothing). The complete registration then replaces the partial one, and EFM1010 is no longer reported. To silence it instead: `dotnet_diagnostic.EFM1010.severity = none`.

## EFM1011

**Configuration classes are not applied to entity types bound to a context's type parameter** (Warning).

A generic context such as `class TenantDb<TEntity> : MicroContext { public MicroSet<TEntity> Items { get; set; } }` maps entity types through its type parameter. The generator can't know which types the type argument binds at run time, so it can't apply configuration classes to them automatically. The warning names the context, the type parameters and the configuration classes that are therefore not applied (classes in the context's assembly whose entity type satisfies the parameter's constraints and is not otherwise reached or applied by hand). Apply the ones the context needs in `OnModelCreating` with `modelBuilder.ApplyConfiguration(...)`. Entity types the generic context names itself still get their classes.

## EFM1012

**Query runs code on the client** (Error, QRY-8).

A query computes its results in the database. Code that has no SQL translation would need every row the query returns, and everything the code reads, to be loaded first, so it is an error unless you allow it:

```csharp
var labels = await db.Orders.Select(o => new { o.Id, Label = Format(o) }).ToListAsync();   // EFM1012: 'Format(o)'
var large = db.Orders.Where(isLarge).ToList();   // EFM1012: isLarge is a Func<Order, bool>
```

The second query compiles because C# turns `db.Orders` into an `IEnumerable<Order>` when the argument is a delegate: it loads the whole table and filters it in memory.

To fix the code, use members that have a translation ([providers.md](providers.md)) and pass an `Expression<Func<…>>` instead of a delegate. Or load what you need and compute from it: `(await db.Orders.Select(o => new { o.Id, o.Total }).ToListAsync()).Select(…)`. `AsEnumerable()` in front of the operator also says that the rest runs in memory.

To allow it instead:

| For | Write | Build | Run time |
|---|---|---|---|
| One query | `db.Orders.AllowClientEvaluation().Select(…)`, anywhere in the query | Not reported | Runs and logs a warning |
| A context | `options.AllowClientEvaluation()` | Still an error: the build can't see the options | Runs and logs a warning |
| A project or solution | `<EfMicroAllowClientEvaluation>true</EfMicroAllowClientEvaluation>` in the project file or `Directory.Build.props` | A warning, also with `TreatWarningsAsErrors` | Runs and logs a warning |

At run time the project property is the switch `Rarugitu.EfMicro.AllowClientEvaluation` in the application's `runtimeconfig.json`, so the application's project decides, also for queries in its libraries. `options.AllowClientEvaluation(false)` turns it off for one context.

The build must see the call of `AllowClientEvaluation()`: in the query itself or on the local variable that holds it, also when `?:`, `??` or `switch` chooses the query. It doesn't look into a helper method that calls it.

`#pragma warning disable EFM1012`, `NoWarn` and `.editorconfig` silence only the build. They leave no trace in the compiled code, so the query still throws unless one of the three above allows it.

Not reported, because nothing is computed for each row on the client:

- code that only gives the result its shape: constructors and initializers, tuples (`ValueTuple.Create(a, b)`), arrays, `?:`, `??`, casts, `ToList()`;
- code that does not depend on a row (`Format(5)`, `DateTime.Now`): it runs once, before the query, and its value is sent as a parameter;
- code whose value the rest of the query does not read.

Code in a delegate that the projection creates (`new Lazy<string>(() => Shout(o.Name))`) counts like code next to it. The delegate can run after the query: it has the values of its row, and the navigations that an `Include` loads. One that reads another navigation is an error.

**The run time checks every query**, before any SQL is sent, because the build can't see everything: expressions held in variables, methods that take or return an `IQueryable`, `Ignore()` and value converters, computed properties of types from other assemblies, and members that only one provider translates (such as `TrimStart('a')`, which SQL Server lacks). Delegates are the exception: `Where(isLarge)` is LINQ to Objects, which EF Micro never sees, so only the build reports it. A condition, sort key or group aggregate without a translation always throws, whatever is allowed.

When allowed client code runs, warning 20500 (`Rarugitu.EfMicro.Query.ClientEvaluationWarning`) gives the code and the number of rows the database returned for it. Text, date, `Guid` and `decimal` literals in the code show as `'?'`, like parameter values. The warning is logged once per query shape and logger factory, and again each time the number of rows has grown tenfold, so a query that runs often does not flood the log.

A third-party provider (PRV-3) may translate more members than PostgreSQL and SQL Server do. Turn the build check off for it with `dotnet_diagnostic.EFM1012.severity = none`; the run-time check stays.

## EFM1013

**Configuration classes of a base context in another assembly are not applied** (Error, MAP-3).

```csharp
// Project Shop
public class OrderConfig : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> b) => b.ToTable("orders").HasQueryFilter("Tenant", o => o.TenantId == Tenant.Current);
}
public class ShopDb : MicroContext { public MicroSet<Order> Orders { get; set; } = null!; }   // gets OrderConfig

// Project Shop.Tests
public class TestShopDb : ShopDb;   // EFM1013: reads the table Orders, without the tenant filter
```

The generator applies configuration classes only to the contexts of the project that declares them. A context derived in another project inherits the sets and `OnModelCreating`, but not these classes. Whatever they set is missing from its model, **including query filters**: such a context reads the rows of every tenant, so this fails the build. The error names the classes. To fix it, do one of these:

- Apply them in the base context's `OnModelCreating`: `modelBuilder.ApplyConfiguration(new OrderConfig())`. They are then no longer applied automatically to the base context, and derived contexts inherit them when their `OnModelCreating`, if any, calls `base.OnModelCreating(modelBuilder)`.
- Apply them in the derived context's `OnModelCreating`. The error stops for an entity type once the project applies any configuration class to it by hand for that context.

The project of the base context records in its generated code which classes were applied, so the check needs that project to be built with this version of EF Micro or a later one. There is no error when the derived context's project passes a `ModelBuilder` or `EntityTypeBuilder<T>` to a method of the base context's assembly, which may apply them, or for contexts that exist only at run time, such as a mocking proxy of a context: these don't get the classes either.

When the context should go without the classes (an administration tool that reads every tenant), allow it where the context is declared, with the reason: `#pragma warning disable EFM1013`. For a whole project, set `dotnet_diagnostic.EFM1013.severity = warning` in `.editorconfig`. Neither changes the model: the classes stay unapplied.

The check looks at the nearest base context in another assembly only. If that context itself lost the classes of its own base context, its project has the error, and a context derived from it is not told about them again. An entity type the derived context leaves out with `Ignore<T>()` still counts; use the pragma there.

## EFM1014

**Query filter captures a value** (Error, FLT-3).

The model is built once, by the first instance of the context, and its query filters with it. What a filter reads through the context is read from the context that runs the query. Anything else it captures stays what the first instance captured, so a tenant filter would show every later request the first request's tenant.

```csharp
public class ShopDb(MicroContextOptions<ShopDb> options, ITenant tenant) : MicroContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var id = tenant.Id;
        modelBuilder.Entity<Order>().HasQueryFilter(o => o.TenantId == id);         // EFM1014: the first instance's tenant
        modelBuilder.Entity<Order>().HasQueryFilter(o => o.TenantId == tenant.Id);  // fixed: a field of the context
    }
}
```

To fix it, do one of these:

- Read the value through the context: a field, property or primary constructor parameter of it. Pass the context, not the service, to a configuration class or helper (`new OrderConfig(this)`, then `o => o.TenantId == db.TenantId`).
- Use a constant or a static member. A static member is read each time a query runs, so `Tenant.Current` over an `AsyncLocal` works.
- If the value is the same for every context, such as a setting, allow it: `o => o.Region == MicroFilter.Shared(settings.Region)`. Each time a model with such a filter is built, warning 20600 (`Rarugitu.EfMicro.Model.SharedFilterValueWarning`) names the filter and the value. The value is still read each time a query runs, but from the object that the first context captured.

Captured queries (`IQueryable<T>`) are not values: they become part of the filter, and the values inside them follow the same rule.

**The model builder checks every filter** when the context type is first used, because the build can't see everything: filters held in variables or built by hand, values inside captured queries, and objects that may be the context itself. The build check stays silent for a captured `object`, and for an interface that a context of the project implements or when the project has no context. Turning EFM1014 off doesn't turn that check off; only `MicroFilter.Shared` does. If a context of another project implements the interface, the build error can be wrong: suppress it there with `#pragma warning disable EFM1014`.

## Runtime errors and warnings

These come from the model builder, the translator and the write pipeline at run time. They are `InvalidOperationException` unless noted; messages start with `EF Micro:` and name what to change.

An error that names a part of a query shows its text, date, `Guid`, `decimal` and binary constants as `'?'` (`Shout(o.Name, '?')`), like parameter values in logs. `EnableSensitiveDataLogging()` shows them.

### Model validation (first use of the context type)

| Cause | What to do |
|---|---|
| A query filter reaches the context instance through a method, property getter, delegate or constructor of another object (`config.CurrentTenant()`), however deep in the captured objects, or through a method call that returns a context. Every instance would use the first instance's values (FLT-3). The search covers up to 100,000 reachable objects; beyond that a value is treated as not holding the context. | Reference the context itself in the filter lambda (`o => o.TenantId == db.TenantId`), or pass the context to the configuration class or helper. |
| A query filter uses a captured value that it does not read through the context (FLT-3, [EFM1014](#efm1014)). | Read it through the context, use a constant or a static member, or allow it with `MicroFilter.Shared(value)`. |
| A query filter uses a captured query typed `IEnumerable<T>` (`IEnumerable<int> allowed = Memberships.Where(...).Select(...)`). | Declare it `IQueryable<T>`: it is then inlined as a subquery that runs with the executing context's values. |
| A query filter with `applyToWrites: true` uses a navigation (FLT-5). | Filter on the entity's own columns. |
| A `[ConcurrencyCheck]` version counter can be NULL (`int? Version`): NULL cannot be incremented (CON-2). | Declare it as `int` or `long`, on a `NOT NULL` column. |
| A navigation has no FK property because the one its name matches is already the FK of another relationship. | Add a separate FK property (`PayerId`) or configure `HasForeignKey`. |
| Several properties have `[ForeignKey("Order")]` for the same navigation. Their order in the composite foreign key is not known, so EF Micro refuses the model, as EF Core does. | Put `[ForeignKey("TenantId,OrderNo")]` on the navigation, in the order of the principal key, or use `HasForeignKey`. |
| A navigation is configured in two relationships with different inverses. | Remove one of the `HasOne`/`HasMany` calls. |
| A complex type contains itself, directly or through another complex type. | Map the type as an entity type with a navigation, or exclude the property. |
| No usable constructor: a non-nullable constructor parameter is bound to a nullable property (`int score` for `int? Score`). | Make the parameter nullable. |
| A collection navigation's type can't be added to (array, `IEnumerable<T>`, `IReadOnly*<T>`) and it has no setter, init accessor or backing field. | Add a setter (it can be private), a backing field named like the property (`_kids`), or declare it as `ICollection<T>` or `List<T>`. |
| Invalid facets or names: max length below 1; a precision on a type whose store type takes none (`string`, integers, enums, `bool`, `Guid`, `DateOnly`, `byte[]`; the type after the value converter counts); a scale on anything but `decimal`; decimal precision below 1 or above 38 (SQL Server) or 1000 (PostgreSQL); a fractional-seconds precision (`DateTime`, `DateTimeOffset`, `TimeOnly`, `TimeSpan`) below 0 or above 7 (SQL Server) or 6 (PostgreSQL); a `float` precision outside 1 to 24 or a `double` precision outside 25 to 53 (`float(n)` selects `real` or `double precision`); scale below 0 or above the precision; on PostgreSQL a max length above 10485760 (the `character varying` limit; SQL Server maps lengths above 4000/8000 to `(max)` instead); a configured character or binary store type with a length the database rejects (`nvarchar(5000)`, `varbinary(9000)`, `char(max)` on SQL Server; `varchar(10485761)` on PostgreSQL); an empty table, view, schema or column name; `IsRequired(false)` on a non-nullable value type. | Fix the configuration. |
| An optional complex type has only nullable members. | Give it a required member, or make the complex property required. |
| An entity or complex type is abstract. | Map a concrete type; EF Micro doesn't map inheritance hierarchies. |
| Two properties map to the same column (compared with the provider's identifier rules: case-sensitive on PostgreSQL, case-insensitive on SQL Server). | Rename one column. |

### Queries

| Cause | Notes |
|---|---|
| Code in the final `Select` has no translation, and nothing allows client evaluation. | The message names the code. How to fix or allow it: [EFM1012](#efm1012). |
| Ordering, `Min`/`Max` or `<`/`>` on an enum stored as text. | Store the enum as a number, or compare for equality. |
| A string method with a `StringComparison` argument. | The database compares with the column's collation. |
| `IgnoreQueryFilters(names)` with a name no entity type in the query has as a filter. | The message lists the named filters of the entity types in the query. |
| A bitwise operator (`&`, `|`, `^`, `~`) on a value stored through a converter in a non-integer column. | Store the flags as a number, or compare whole values. |
| `Where`, `Any`, `Count` or `All` with a condition on groups after `Take` or `Skip`. | Project the groups first: `GroupBy(...).OrderBy(...).Take(n).Select(g => new { g.Key, ... }).Where(...)`. |
| A member set only by a constructor is read, sorted, grouped or joined by, or the object is a key or compared with `==`: `Select(o => new Row(o.Id, o.Name)).Where(r => r.Name == "x")` with an ordinary class `Row`, or with a record that declares `Name` itself. The constructor can change the value, so SQL would filter on another one. | Use a positional record, an anonymous type, or an object initializer: `new Row { Name = o.Name }`. Or filter before the `Select`. What counts as known: [providers.md](providers.md#known-limits). |
| Under NativeAOT or trimming: the same error for a positional record that the generator did not see (a query expression built at run time, or a query in a project without the `Rarugitu.EfMicro` package). | Reference the package in that project, or keep the method that identifies the record: `[DynamicDependency("Deconstruct", typeof(Row))]`. |
| `new P { X = ..., Y = ... }` on both sides of a set operation, a join key or `==`, with different members or constructors. | Set the same members on both sides, in any order. |
| A value computed after `Distinct()` on the elements of a group: `g.Select(x => x.Name).Distinct().Sum(n => n.Length)`. | Compute it before `Distinct()` if equal results count once, or load the distinct values. `g.Distinct()` on the grouped entities themselves changes nothing and is ignored. |
| Two values stored through different value conversions are compared or combined (a `decimal` stored as hundredths with one stored as is, an enum stored as text with one stored as a number), or `SetProperty` sets a property to such a value of another one. | Configure the same conversion for both. What counts as the same: [PRD section 11](PRD.md#11-behavioral-differences-from-ef-core). |
| `Min`/`Max` of `Guid` or `byte[]`; on SQL Server a subquery in an aggregate over group rows; on SQL Server date arithmetic with `TimeSpan` values. | See [providers.md](providers.md). |
| `GetValueOrDefault()` on a type whose default can't be written through its mapping. | Use `GetValueOrDefault(value)` or `??`. |
| Under NativeAOT: a collection projection of an enum or user struct that the generator did not see (a query expression built at run time) or can't name (nested in a generic type, `[Obsolete(error: true)]`). | Call `GeneratedCodeRegistry.RegisterCollectionElement<T>()` at startup with a type you can name, or project the elements into a class. |
| `FindAsync(null)` throws `ArgumentNullException`; `FindAsync(new object?[] { null })` throws `ArgumentException` naming the key part. | |
| A query combines queryables of different context instances (a captured `otherDb.Items`, a `Concat` with another instance's set). | Thrown before any SQL is sent, as in EF Core. Use one context instance per query. |
| The non-generic `IQueryProvider.CreateQuery`/`Execute` (dynamic LINQ libraries). | `NotSupportedException`: use `CreateQuery<TElement>`/`Execute<TResult>` or the generic `Queryable` operators. |

### Values and materialization

| Cause | Notes |
|---|---|
| PostgreSQL: a `DateTime` with `Kind=Unspecified` sent to `timestamp with time zone`, or `Kind=Utc` sent to `timestamp without time zone`. | Rules in [providers.md](providers.md#postgresql-datetime-rules). The message doesn't contain the value. |
| SQL Server: a `TimeSpan` of 24 hours or more, or a negative one, sent to `time`. | Store it through a converter (ticks in a `bigint`). |
| A column returns NULL for a non-nullable property (reference types included). | Declare the property nullable (`string?`). Scalar projections still read NULL as null. |
| A value converter fails while a row is read (unknown enum name, unknown `bool` text, overflow). | For an entity the message names the column and the property; for a scalar or anonymous-type projection it names the column (and the member it is projected into when that has another name) or the projected member, the result type and the store type. The stored value is only in the inner exception. |

### Writes

| Cause | Notes |
|---|---|
| `ExecuteUpdateAsync`/`ExecuteDeleteAsync` fail in the database. | `MicroUpdateException`, provider exception as `InnerException`, provider text in the message only with sensitive data logging. |
| An insert fails with a NOT NULL violation on a key EF Micro treats as store-generated. | The `MicroUpdateException` message says the value is not sent and suggests `[DatabaseGenerated(DatabaseGeneratedOption.None)]` or `ValueGeneratedNever()`. |
| An insert affects no row (a trigger or rule skipped it), or the driver reports a negative row count. | `MicroUpdateException` (a row skipped by a SQL Server `INSTEAD OF` trigger is noticed only when values are read back); a failed range is rolled back. `EntityIndex` names the entity when the provider tells which statement failed. |
| A write, `ExecuteUpdateAsync` or `ExecuteDeleteAsync` on a keyless entity type. | Thrown before any SQL is sent (MAP-8). |
| `UpdateAsync`/`DeleteAsync` affect no row. | `MicroConcurrencyException`; key values are on `KeyValues` and in the message only with sensitive data logging. |

### Contexts and transactions

| Cause | Notes |
|---|---|
| The `MicroContext` constructor gets options built for another context type. | Give each context a constructor that takes `MicroContextOptions<TContext>`. |
| A second operation starts on a context while a transaction is active, including an ambient `TransactionScope` on connections that enlist in it (TX-3). | Commit, rollback and savepoint calls count as operations. `Enlist=false` connections are not guarded. |
| `BeginTransactionAsync` is called inside a `TransactionScope` on a connection that enlists in it (TX-5). | As in EF Core. The scope is the transaction; or begin one in a `TransactionScopeOption.Suppress` scope, or with `Enlist=false`. |
| A context or transaction is disposed while an operation still runs in the transaction. | The transaction is rolled back, and its connection released, when that operation ends or its enumerator is disposed. |
| PostgreSQL: `CommitAsync` after a command in the transaction failed. | The transaction was already rolled back by PostgreSQL; nothing in it was saved. Inner exception: `PostgresException` 25P02. |
| PostgreSQL: a query, `ExecuteUpdate` or `ExecuteDelete` failed in a `TransactionScope` and the database aborted the transaction. | EF Micro rolls the ambient transaction back: later operations in the scope fail, and disposing the completed scope throws `TransactionAbortedException` (inner: `InvalidOperationException` "EF Micro: a command in this TransactionScope failed, and the database then aborted the whole transaction ..."). Failed writes don't cause this: they have savepoints. |
| `InsertRangeAsync` can't start its transaction on a user `DbConnection` that has a transaction EF Micro doesn't know about. | Pass the transaction to `UseTransaction` (TX-4). |

### Log events

| Event ID | Name | Level |
|---|---|---|
| 20101 | `Rarugitu.EfMicro.Database.Command.CommandExecuted` | Information |
| 20102 | `Rarugitu.EfMicro.Database.Command.CommandError` | Error |
| 20200, 20202, 20204 | `Rarugitu.EfMicro.Database.Transaction.TransactionStarted`, `TransactionCommitted`, `TransactionRolledBack` | Debug |
| 20500 | `Rarugitu.EfMicro.Query.ClientEvaluationWarning` (see [EFM1012](#efm1012)) | Warning |
| 20504 | `Rarugitu.EfMicro.Query.MultipleCollectionIncludeWarning` | Warning |
| 20520 | `Rarugitu.EfMicro.Query.QueryCacheFullWarning` | Warning |
| 20600 | `Rarugitu.EfMicro.Model.SharedFilterValueWarning` (see [EFM1014](#efm1014)) | Warning |

Event 20101 for a query is written when its reader is closed: `Executed DbCommand (12ms, 30 rows read in 1215ms) [Parameters=[...], ...]`. `Elapsed` is the execution time (until the reader opened, as in EF Core), `TotalElapsed` the time until the reader was closed, which includes the time the caller spent between rows; `Rows` is the number of rows read. Writes log `Executed DbCommand (12ms, 1 rows)`. An error thrown while reading rows, rather than while executing the command, is not logged as a failed command.

### Query caches

Each context type keeps three caches: query plans, query shapes (which skip parameter extraction for warm queries) and `ExecuteUpdate`/`ExecuteDelete` plans. Each holds at most 10,000 entries and then evicts the least recently used ones; an evicted query is compiled again the next time it runs. The first time a cache has to evict, warning 20520 is logged once per cache and logger factory:

> The query plan cache of 'App.ShopDb' reached its limit of 10000 entries: from now on the least recently used entries are evicted and compiled again when they are used. This usually means that queries put changing values into the expression tree, for example with Expression.Constant(value) in dynamically built queries, instead of capturing them in variables, which become parameters.

Constants are part of a query's shape, so each distinct constant value gets its own plan. Capture changing values in variables (they become parameters) instead of building `Expression.Constant` nodes. `TagWith` text is not part of the shape.

Metrics, on the `Rarugitu.EfMicro` meter:

| Instrument | Type | Meaning |
|---|---|---|
| `rarugitu.efmicro.query.cache.entries` | observable up-down counter, `{entry}` | Current entries of each cache. |
| `rarugitu.efmicro.query.cache.misses` | counter, `{miss}` | Misses. A `query_plan` or `write_plan` miss compiles a plan; a `query_shape` miss runs parameter extraction. The shape cache is used once a query plan is reused: before that, queries run parameter extraction without looking for their shapes, and no `query_shape` misses are counted. |

Both carry `rarugitu.efmicro.query.cache.kind` (`query_plan`, `query_shape`, `write_plan`), `rarugitu.efmicro.context` (the context type's full name) and `db.system.name`.

### Spans and command metrics

A command's span (`ActivitySource` `Rarugitu.EfMicro`) is current while the command executes, so the driver's span is its child. A query's span starts before its command executes, gets a `received-first-response` event when the reader opens, and ends when the reader is closed. Single-table queries are named `SELECT <table>` and carry `db.collection.name`; other queries are named `SELECT`. `db.client.operation.duration` is the execution time. On errors, `error.type` and `db.response.status_code` hold the database's error code (the SQLSTATE on PostgreSQL, the error number on SQL Server, e.g. `2627`); other exceptions give the exception type's full name in `error.type`.
