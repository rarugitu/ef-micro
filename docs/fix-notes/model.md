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
