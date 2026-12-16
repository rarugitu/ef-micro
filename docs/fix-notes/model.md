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
