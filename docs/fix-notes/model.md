# Fix notes: model area

Notes for the docs agent: per task, the doc change needed, the behavior decision, and differences from EF Core that
belong in PRD §11.

## S-1 Query filters bind to the first context instance

- **Fix:** at model finalization every query filter is rewritten by `FilterContextBinder`
  (`src/Rarugitu.EfMicro/Query/Translation/FilterContextBinder.cs`, called from `ModelFinalizer.ValidateFilters`; the
  building context is now passed to `ModelFinalizer.FinalizeModel` by `ContextServices.Build`). Every access chain
  (constant, field, property, reference conversion) whose value is the context instance that built the model becomes a
  constant holding that instance, whatever its static type (`closure.db`, `config.<db>P`, `config._db`, a static
  helper's parameter, `IMyTenantSource source = this`). `FilterParameterizer` already replaced such constants with the
  executing context, so reads, navigation/Include filters, `ExecuteUpdate/DeleteAsync` and `applyToWrites` filters on
  `UpdateAsync`/`DeleteAsync` all use the executing instance's values.
- **Cannot-rebind error (new model validation error):** when a filter reaches the building context through code EF
  Micro cannot see into, the model is invalid: "The query filter '...' on 'X' reaches the context instance that built
  the model through '...', which cannot be rebound to the executing context: every context instance would use the
  first instance's values (FLT-3). Reference the context itself in the filter lambda ...". Detected cases: a value
  passed to a method, property getter, delegate invocation, constructor, indexer or user-defined operator that is the
  context's delegate target or holds the context in its fields (checked through the value's fields and one more level
  of fields, plus compiler-generated closures and delegate targets at any depth); a method call (or other computed
  node) that returns a context. Chains that start at the context itself (`this._tenantProvider.TenantId`) are rebound
  as a whole and not flagged. Known limit: a context reference hidden deeper than two levels of user objects, or in an
  array/collection, is not detected (it is frozen as before).
- **Docs:** PRD FLT-3 should say the value is per context instance whether the filter is written in `OnModelCreating`,
  in an `IEntityTypeConfiguration` that receives the context (constructor parameter or field), or in a static helper
  that receives it; and that reaching the context through a method/property/delegate of another object is a model
  error. README filter section: same, with the configuration-class example `new OrderConfig(this)`.
- **EF Core comparison (PRD §11):** EF Core replaces every expression whose static type is the context type (or a base
  type/interface of it, except `object`), by type, without evaluating. EF Micro replaces by value (the building
  instance), so it also handles `object`-typed chains, leaves other context instances alone, and reports the
  unbindable shapes instead of silently freezing them (EF Core freezes a `config.CurrentTenant()` call too).

## S-4 Two navigations silently share one FK property

- **Fix:** `ModelFinalizer.FindForeignKeyProperties` no longer lets the name-based convention pick a dependent property
  that is already the FK of another relationship, nor (when the property was not found through the navigation's own
  name, i.e. through the principal type name) a property that another reference navigation to the same principal
  claims through its own name (`<Navigation>Id` / `<Navigation><Key>`). The navigation then gets the existing "has no
  foreign key property ... add 'PayerId'" error, with an extra sentence naming the property that matched but is taken.
  Declaration order does not decide which navigation keeps the property. Explicit FKs (`HasForeignKey`,
  `[ForeignKey]`) may still share a property, as in EF Core.
- **Docs:** REL-1 / README relationships: "a foreign key property found by naming convention is used by one
  relationship only; two navigations to the same principal need one FK property each (e.g. `CustomerId`, `PayerId`)
  or an explicit `HasForeignKey`/`[ForeignKey]`".
- **EF Core comparison:** EF Core gives the second navigation a shadow FK (`PayerId`); EF Micro has no shadow FKs
  (REL-1), so it is a validation error. Already covered by the REL-1 difference in PRD §11.

## M-4 Private setters / get-only auto-properties on a base class (runtime/reflection side)

- **Fix (runtime only; the gen agent fixes `ModelExtractor.cs`):** `TypeBase.DiscoverMembers` now reflects each
  property from its declaring type (a property inherited from a base class, reflected through the derived type, hides
  its private accessors), so `EntityBase<TKey>.Id { get; private set; }` and private `init` accessors on base classes
  are found. The compiler backing field of a get-only auto-property is looked up on the property's declaring type
  (generic or not, any assembly). An override that redeclares only the getter uses the setter of the declaration it
  overrides (as the generator does through `OverriddenProperty`); a `new` property does not borrow the hidden
  property's setter. `ReflectionPropertyAccessor` takes that setter and its compiled setter calls the setter method
  directly. `ContextServices.SetProperties` walks base context types, so a private `MicroSet<T>` on a base context is
  mapped and initialized without the generator, as with it. The conventional field names (`_camel`, `_Name`,
  `m_camel`) keep their rule (the type itself, or a non-private field of a base type), which already matched the
  generator.
- With the generator, members of generic base classes are left to the runtime; with this fix they work (integration
  test `BaseClassMemberRoundTripTests` passes on the generator path without generator changes).
- Known remaining difference: the generator requires a conventional field (`_name`) to have the property's type; the
  reflection path does not check the type (unchanged, it matters for navigations such as
  `IReadOnlyCollection<T> Kids => _kids`, which belong to M-2).
- **Docs:** MAP-6 should say non-public setters, init accessors and get-only auto-properties work when declared on a
  base class too (generic or not, same or another assembly), and that an override redeclaring only the getter uses
  the inherited setter. README "entity shapes": DDD base classes such as `EntityBase<TKey> { TKey Id { get; private
  set; } }` are supported.

## M-3 Computed get-only properties make the model invalid

- **Fix:** `ModelFinalizer.IsComputed` (used by `Classify`): a property that would be a scalar or complex property is
  ignored by convention when it has no setter, no backing field and no constructor parameter with its name
  (case-insensitive) on any constructor, unless it is configured with the Fluent API (`Property(...)`, which keeps the
  existing "must be bound to constructor parameters" error). Navigations are not affected (get-only collection
  navigations stay mapped, see M-2). The generator and reflection paths use the same inputs (the generated member's
  `CanSet` or the reflected setter/backing field; the generated or reflected constructors' parameter names), so they
  agree; no generator change was needed.
- To agree with the generator, the reflection path now accepts a conventional field (`_camel`, `_Name`, `m_camel`)
  only when its type equals the property type (`int Tags => _tags.Count` with `List<string> _tags` is computed).
  This also means `IReadOnlyCollection<T> Kids => _kids.AsReadOnly()` no longer uses `_kids` as its backing field on
  the reflection path (it never did with the generator); qexec's M-2 fix decides how such navigations are filled.
- **Docs:** MAP-5 / README entity shapes: "properties without a setter or backing field (computed properties such as
  `FullName => First + " " + Last`) are not mapped, unless a constructor parameter has the same name; configure one
  with `Property(...)` only together with such a constructor parameter". Same as EF Core, nothing for PRD §11.

## M-6 Namespaces starting with "System" lose navigations

- **Fix:** `ModelFinalizer.IsEntityCandidate` treats a type as BCL only when its namespace is `System` or starts with
  `System.` (the generator's `SymbolHelpers.IsInSystemNamespace` rule), so `namespace SystemsDomain` types are
  navigation targets again.
- **Docs:** none needed beyond the changelog (behavior now matches the docs).

## M-5 Class-level `[NotMapped]` is ignored

- **Fix:** a class with `[NotMapped]` (inherited attribute lookup) is excluded like `modelBuilder.Ignore<T>()`: an
  entity type added by a `MicroSet<T>` property is removed at finalization, and navigations (reference or collection)
  and complex-shaped properties of that type are ignored. Fluent API configuration of the type (`Entity<T>()`,
  `ApplyConfiguration`, which now marks `EntityType.IsConfiguredExplicitly` in the `EntityTypeBuilder` constructor)
  wins over the attribute, as in EF Core. Value-converted scalar properties of a `[NotMapped]` type are not affected.
- The generator still emits accessors for such types (harmless, unused); it was not changed.
- **Docs:** PRD MAP-2 already lists `[NotMapped]`; the README/MAP-2 text can add "on a property or a class (the class
  is excluded unless configured with `Entity<T>()`)". Same as EF Core.

## M-7 Recursive complex type never terminates

- **Fix:** when member classification turns a member into a complex property, `ModelFinalizer.FindComplexCycle`
  walks the containing complex properties up to the entity; if the member's type is already on that path, the model
  gets a validation error ("The complex property 'Tree.Root#Node.Child' contains its own type 'Node' (Node -> Child).
  Complex types cannot be recursive (VAL-1): map the type as an entity type with a navigation, or exclude the property
  ([NotMapped] or Ignore).") and the member is not expanded further. Direct and indirect (Ping -> Pong -> Ping)
  cycles are detected; the same complex type used twice side by side is fine. The generator already stopped (it
  keeps a seen-set). Not re-run on the old code: the repro exhausts memory, which is unsafe on the shared machine.
- **Docs:** VAL-1: "complex types can nest, but not recursively (a complex type cannot contain itself, directly or
  through another complex type)". EF Core does not support recursive complex types either.

## M-9 Self-referencing relationship not paired by convention

- **Fix (`ModelFinalizer.DiscoverRelationship`):**
  - Self-reference: when counting the navigations "in the same direction" that convention would also have to pair,
    the inverse candidates are no longer counted again (in a self-referencing type both directions are in one list),
    so `Employee { int? ManagerId; Employee? Manager; List<Employee> Reports; }` pairs Manager/Reports into one
    relationship with FK `ManagerId`, as in EF Core.
  - `[InverseProperty]` on one side only: a candidate on the other side whose `[InverseProperty]` names the
    navigation pairs with it directly, and navigations already claimed that way are not counted as competitors
    (`Post { Author; Editor }` with `[InverseProperty]` only on `Person.Authored`/`Person.Edited`).
  - A genuinely ambiguous case reports one error that lists the candidates (and the competing navigations in the same
    direction); all navigations involved are consumed, so there is no follow-up "add 'EmployeeId'" error.
  - A one-to-many whose only name match is the dependent's primary key now says so ("'Child.ParentId' matches by name
    but is the primary key of 'Child', which cannot also be the foreign key of a one-to-many relationship ... add a
    separate foreign key property ..., or configure a one-to-one relationship") instead of asking to add the
    existing property.
- **Docs:** REL-1 / README relationships: self-referencing relationships (`Manager`/`Reports`) are discovered by
  convention; `[InverseProperty]` may be put on either side. Same as EF Core.

## M-11 Constructor parameter `int` bound to an `int?` property

- **Fix:** constructor binding (`ModelFinalizer.Compatible`, used for reflected and generated constructors) no longer
  binds a non-nullable value-type parameter (`int`, a non-nullable struct complex type) to a nullable member (`int?`,
  `Size?`), as in EF Core. Another usable constructor (e.g. parameterless) is chosen as before; when none is usable the
  "No usable constructor" model error now also lists such parameters ("'score' (Int32) for 'Rating.Score' (Int32?)
  ... Make the parameter nullable."). Previously generated code threw a bare `NullReferenceException` for a NULL row
  and reflection silently passed 0.
- **Docs:** MAP-5 constructor binding: "a parameter must be able to receive every value of its property: a nullable
  property needs a nullable parameter". Same as EF Core.

## M-8 bool ↔ string converter reads unknown text as false

- **Decision (given):** keep EF Micro's written values. `HasConversion<string>()` on `bool` writes `"true"`/`"false"`;
  reading accepts exactly the converter's two strings, case-insensitively, and any other text throws.
- **Fix:** `BoolToStringConverter(falseValue, trueValue)` (public, used by `HasConversion<string>()` with
  `"false"`/`"true"`, and by users for e.g. `"N"`/`"Y"`) throws a `FormatException` ("the stored text is not a boolean
  value of this conversion: expected 'true' or 'false' (case-insensitive)") instead of returning `false`. Entity
  materialization (`EntityMaterializer.ReadProperty`, used by the checked path, the fast path's constructor arguments
  and the boxed column setter) wraps conversion failures (`FormatException`, `OverflowException`,
  `InvalidCastException`, `ArgumentException`) in an `InvalidOperationException` that names the column and the property
  ("the value of the column 'Flag' could not be read into the property 'Row.Flag' of type 'Boolean' through its value
  converter (FormatException). See the inner exception."). The stored value is not put in the message (it may be
  sensitive); it is in the inner exception. This also covers the M-12 item "conversion/overflow/enum-parse errors carry
  no column or property name" for entity reads. Not covered: scalar projections (`Select(r => r.Flag)`) read through
  `ShaperRuntime.Read`, which has no property; there the converter's own message is what the user sees.
- **EF Core 10 comparison (checked with a throwaway app against Microsoft.EntityFrameworkCore.SqlServer 10.0.4):**
  `Property(i => i.Flag).HasConversion<string>()` uses EF Core's `BoolToStringConverter("0", "1")`, store type
  `nvarchar(1)`: it writes `'1'`/`'0'`, and reads by the first character only, so `'1'` → true and everything else
  (`'0'`, `'True'`, `'true'`, `'yes'`, `'Y'`, `''`, `'abc'`) → false, without an error.
- **PRD §11 (difference from EF Core):** `HasConversion<string>()` on `bool` stores `"true"`/`"false"` (EF Core stores
  `"1"`/`"0"`), and unknown stored text is an error rather than `false`. Data written by EF Core's default bool/string
  conversion is not readable with it: use `HasConversion(new BoolToStringConverter("0", "1"))` for such columns.
- **Docs:** VAL-4 (converter list): `BoolToStringConverter` accepts only its two strings (case-insensitive) when
  reading; `diagnostics.md` or the errors section: materialization conversion errors name the column and property.

## M-12 Smaller model issues

Each sub-item, its fix (or why not) and the EF Core 10 behavior (checked with throwaway apps against
Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4 and a postgres:15 container, unless noted).

- **NULL into a non-nullable `string`: now an error.** `EntityMaterializer.CheckNotNull` (checked path, constructor
  arguments, boxed setters) throws for NULL whenever the property is not nullable (`!IProperty.IsNullable`), not only
  for non-nullable value types: "the column 'Note' returned NULL for the non-nullable property 'Row.Note' of type
  'String'". This also covers a `Nullable<T>` property configured `IsRequired()`. EF Core 10 throws too
  (`InvalidCastException: Column 'Name' is null`, or with `EnableDetailedErrors()` an `InvalidOperationException` naming
  the property). Scalar projections (`Select(r => r.Name)`) still read NULL as null. Changed existing test:
  `Query/MaterializerTests.cs` (`A_null_in_a_column_the_model_declares_non_nullable_reads_as_before` became
  `..._is_an_error`; the seed of row 2 stores `''` instead of NULL in the non-nullable `Name`). Behavior change for
  users whose non-nullable string properties map nullable columns that hold NULLs: declare them `string?`.
- **Materializer catch-all (EntityMaterializer.cs:47-67): narrowed.** The fast path now retries the row with the checked
  path only for `InvalidCastException`, `OverflowException` and `System.Data.SqlTypes.SqlNullValueException` (what the
  providers' typed getters throw for NULL or a column of another type). An exception from a constructor, setter or
  converter propagates at once, so user code no longer runs twice for a row. The "check all NULLs after a failed row"
  plan switch is removed: a NULL in a non-nullable column is now always an error, so it had no purpose.
- **Conversion errors carry no column/property name:** fixed in M-8 (`EntityMaterializer.ReadProperty` wraps
  `FormatException`/`OverflowException`/`InvalidCastException`/`ArgumentException` with the column and property).
  Left: scalar projections (`ShaperRuntime.Read`) have no property to name.
- **Enum names stored as text: read exactly first, then ignoring case** (`EnumNames.Parse`, used by
  `EnumToStringConverter<T>` and the runtime `HasConversion<string>()` converter). A number in the text is read as that
  value (as `Enum.Parse` and EF Core do); any other text is an error naming the column and property. EF Core 10 reads
  `'closed'` and `'1'` and throws "Cannot convert string value 'Bogus' from the database to any value in the mapped
  'Status' enum" for unknown text. Filters (`s.Status == Status.Closed`) still compare the stored text as the database
  does (case-sensitive on PostgreSQL), as in EF Core.
- **`(Flags & X) != 0` on flags stored as text: a translation error** ("a bitwise operator cannot be applied to a value
  stored through a value converter in a non-integer column"), raised for `&`, `|` and `^` when an operand is stored
  through a converter whose provider type is not an integer type (also `ulong` stored as decimal). Left: `~x` on such
  a column (the unary branch of `TranslateUnary` is being changed by the qexpr agent; not touched to avoid a conflict).
- **`SetProperty(c => c.Active, c => !c.Active)` with a bool→int converter: works.** A condition set into a boolean
  stored through a converter to a non-bool type is written as `CASE WHEN <condition> THEN <converted true> ELSE
  <converted false> END` (`QueryTranslator.Write.cs`).
- **Facets and names are validated (model errors):** max length < 1; precision < 1; scale < 0 or > precision; decimal
  precision > 38 (SQL Server) or > 1000 (PostgreSQL), checked in the providers' `ValidateModel`; an empty or
  whitespace name given to `ToTable`/`ToView`, a schema or `HasColumnName`; `IsRequired(false)` on a non-nullable value
  type (property, or struct complex property). EF Core 10 differs: `HasMaxLength(-5)` throws `ArgumentOutOfRange` at
  configuration, but `HasMaxLength(-1)`/`(0)` and `HasPrecision(50,60)` are accepted (the database fails later),
  `ToTable("")`/`HasColumnName("")` fall back to the default names, and `IsRequired(false)` on `int` is ignored
  (`IsNullable` stays false). EF Micro is stricter (PRD §11). Left: precision on non-decimal types is not used by EF
  Micro and is not validated; PostgreSQL 15's negative scale / scale > precision forms are rejected; maximum text
  lengths are not checked against provider limits.
- **Optional complex type with only nullable members: now a model error**, as in EF Core 10 ("this mapping requires at
  least one required property ... Configure the property with a shadow discriminator ... or map this complex property
  to a JSON column"). EF Micro has neither discriminators nor JSON columns, so the message asks for a required member or
  a required complex property. Behavior change for models that relied on the old (lossy) reading.
- **Duplicate-column check uses the provider's identifier rules:** new public virtual
  `DatabaseProvider.IdentifierComparer` (default `StringComparer.OrdinalIgnoreCase`, as SQL Server's default
  collations; PostgreSQL overrides with `Ordinal`, since quoted identifiers are case-sensitive). `id`/`ID` is valid on
  PostgreSQL and still an error on SQL Server (a false positive only with a case-sensitive catalog collation).
- **Abstract set type: now a model error** for abstract entity types and abstract complex types ("is abstract, so EF
  Micro cannot create its instances when it reads rows. EF Micro does not map inheritance hierarchies ..."). EF Core 10
  also refuses it ("cannot be instantiated because its corresponding CLR type is abstract and there is no derived
  entity type in the model").
- **BCL `[ComplexType]` on structs:** not a code issue. `System.ComponentModel.DataAnnotations.Schema.ComplexTypeAttribute`
  is declared `[AttributeUsage(AttributeTargets.Class)]`, so the compiler refuses it on a struct; structs (and
  `record struct`s) are complex types through `ComplexProperty(...)`. Doc change needed (VAL-1, MAP-2): "`[ComplexType]`
  (classes and records) or `ComplexProperty` (classes, records and structs)".
- **Docs:** PRD §11: the stricter validation above (facets, names, `IsRequired(false)` on value types, optional complex
  types, abstract types), NULL in non-nullable reference properties is an error, enum names are read ignoring case,
  bitwise operators on converted non-integer columns are refused. `diagnostics.md`: the new model errors and the
  materialization errors (NULL in a non-nullable property, conversion errors naming column and property).
  `ARCHITECTURE.md` (materializer section): the fast path retries only provider read errors and no longer switches to
  "check all NULLs"; the provider section: `DatabaseProvider.IdentifierComparer`.

## S-1 follow-up (review): captured queries and deep object graphs in query filters

- **Captured query in a filter (HIGH, cross-tenant).** `var allowed = Memberships.Where(m => m.UserId == UserId)
  .Select(m => m.TenantId); HasQueryFilter(o => allowed.Contains(o.TenantId))`: `FilterContextBinder` treated any
  `IQueryable` as a leaf, and `FilterParameterizer` made the captured query a list parameter, evaluated through the
  query's own provider, i.e. the context that built the model (other users saw that user's tenants; after that context
  was disposed every query threw `ObjectDisposedException`). Write filters (`applyToWrites`) used the same path.
  **Fix:** the binder inlines captured EF Micro queries at model build: a field/property chain of an `IQueryable` type
  whose value is a query of `MicroQueryProvider` (a closure's `allowed`, or the context's own `Memberships` set) is
  replaced by the query's expression, which is then bound like the rest of the filter (context references inside it
  become the context constant). The filter is translated with a subquery (`"TenantId" IN (SELECT ... WHERE "UserId" =
  @__ef_filter_...)`, or `EXISTS` for `Memberships.Any(...)`) whose values come from the executing context, for
  reads, `ExecuteUpdate/ExecuteDelete` and single-row `UpdateAsync/DeleteAsync`. This is how regular queries treat a
  captured queryable (`ParameterExtractor`), and as in EF Core the query's shape is taken once, at model build (values
  a query captured as plain locals, e.g. `var id = UserId; ... m.UserId == id`, are fixed, like any captured local).
  A captured query typed as a sequence (`IEnumerable<int> allowed = ...`) cannot be inlined; it is now reported as a
  filter that cannot be rebound, with the advice to declare it `IQueryable<T>`. Queries of other providers
  (`AsQueryable()` over a list) are left as values, as before.
- **Context deep in a captured object graph (LOW-MEDIUM).** The search for the context behind a value passed to a
  getter, method or delegate went one level into user objects (`ReferenceScanDepth = 1`), so `o => o.TenantId ==
  h.Tenant` with `h -> H1 -> H2 -> H3 -> db` and `Tenant` a getter froze the first instance silently. **Fix:** a
  breadth-first search over every object reachable through instance fields (queries and their providers included),
  with a visited set, so depth and cycles do not matter. Not searched: strings, primitives, enums, arrays (so the
  elements of collections), reflection objects, other context instances; delegates are searched through their
  targets. A guard stops after 100 000 objects (a value reaching a whole service container); past it the value is
  treated as not holding the context. Field-only chains (`h.Next.Next.Next.Db.TenantId`) are still rebound per
  instance.
- **Tests:** `Fixes/Model/QueryFilterCapturedQueryTests.cs` (unit: subquery and per-instance values on both
  providers with the building context disposed, a context set in a filter, a query typed as a sequence, deep getter
  graph error, deep field chain rebound, cyclic graph) and `Fixes/Model/CapturedQueryFilterTests.cs` (integration,
  PostgreSQL and SQL Server: two users' tenants for reads, `UpdateAsync` of another user's row rejected,
  `ExecuteDeleteAsync`, queries after the building context is disposed).
- **Docs:** FLT-3 (`docs/PRD.md`, and the filters section of `docs/ARCHITECTURE.md`): a filter may use a query captured
  in `OnModelCreating` (or the context's sets); it is inlined as a subquery run with the executing context's values.
  A captured query must be typed `IQueryable<T>`. The model error for unbindable filters also covers a context
  reached through a getter anywhere in a captured object graph.
