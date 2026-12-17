# Fix notes: qexec (Q-2, G-5, M-2, G-2)

Notes for the docs agent. Each section lists the doc changes needed, the behavior decision and any difference from EF Core.

## Q-2 Client code in the final projection reads complete collections

**Behavior now.** When the final projection runs client code (a method call, a constructor, a member initializer, an
operator) over a value that holds a collection filled by later rows (a collection projection such as
`c.Orders.Select(...).ToList()`, or an entity with included collections), EF Micro buffers the result: the shaper reads
the first row's values (entities, scalars, started collections) into an array, the rest of the result's rows fill the
collections, and the client code runs over the array when the result is complete. The same applies to the elements of a
collection projection whose client code reads their own nested collections (deepest collections are completed first).
This holds for single and split queries, sync, async, streaming, `First`/`Single`. Anonymous types and plain bindings
need no deferral (they only store references), so their shaping is unchanged.

A NULL read into a non-nullable value type inside deferred client code still throws the usual "the query returned NULL
for ..." error, when the client code uses the value.

**Decision:** buffering per root (matches PRD QRY-8), as decided by the user; no translation error.

**Docs to update:**
- `docs/PRD.md` QRY-8 (and §4 principle 2): add "Client code in the final projection sees complete collections: it runs
  once all rows of the result (and of its collections) were read; single queries still stream one result at a time."
- `docs/ARCHITECTURE.md` §6 step 4 / shaping (single-query coordinator): the shaper of a projection whose client code
  reads a collection is split in two: a capture step that reads the row values into an array, and a finish step that
  runs the client code when the result is complete (`QueryPlan.Finish`, `CollectionNode.Finish`).
- No EF Core difference: EF Core also gives client code complete collections.

## G-5 AsSingleQuery() silences the REL-5 runtime warning; logged once per plan

**Behavior now.** The runtime warning `MultipleCollectionIncludeWarning` (event 20504) is logged only when a single
query loads two or more collection Includes and neither `AsSplitQuery()` nor `AsSingleQuery()` was called. It is logged
once per query plan and logger factory (the plan remembers the query `ILogger` instances that logged it; a factory hands
out one logger instance per category), not on every execution.

**Decisions:** `AsSingleQuery()` silences it, as `docs/diagnostics.md` (EFM1004) already says. "Once per plan" is kept
per logger factory, because plans are shared by every context of a type: a second application component with its own
logger factory (or a test capturing logs) still sees the warning once. This matches EF Core, which logs the warning when
it compiles a query and caches compiled queries per logger configuration.

**Docs to update:**
- `docs/diagnostics.md` EFM1004: keep "AsSingleQuery() also silences the runtime warning"; add "The runtime warning is
  logged once per query shape and logger factory, not on every execution."
- `docs/PRD.md` REL-5 (if it describes the warning): same sentence.

## M-2 Include fills every collection navigation shape the model accepts

**Behavior now.** Include fix-up (and inverse fix-up of reference Includes) goes through one per-navigation accessor
(`Internal/NavigationCollections.cs`, `NavigationCollectionAccessor`), which uses the generated
`GeneratedCollectionFactory` when there is one and the same shapes through shared generic code otherwise (the reflection
fallback behaves the same; tested without the generator in `tests/Rarugitu.EfMicro.Tests/Fixes/Qexec`).
- An existing collection that can be added to (`ICollection<T>` that is not read-only and not an array) is filled in place.
- A null collection is created with the declared shape: `List<T>` for `List<T>`, `IList<T>`, `ICollection<T>`,
  `IEnumerable<T>`, `IReadOnlyCollection<T>`, `IReadOnlyList<T>`; `HashSet<T>` for `HashSet<T>`, `ISet<T>`,
  `IReadOnlySet<T>`; `Collection<T>` and `ObservableCollection<T>` as themselves; `T[]` as an array. Included
  collections are never left null (empty collection when there are no related rows).
- An existing collection that cannot be added to (an array, `[]` for an interface type, a read-only wrapper) is replaced
  by a new collection of the declared shape holding the existing items and the new ones, through the setter, init
  accessor or backing field.
- A property without a setter whose collection lives in a backing field of another type (`IReadOnlyCollection<Kid>
  Kids => _kids.AsReadOnly()` with `List<Kid> _kids`) is read and written through the field (`_kids`, `_Kids`, `m_kids`
  or the compiler backing field), like EF Core's default field access.
- Arrays are written when the result is complete (once per result in single and split queries; once per row for inverse
  fix-up in queries without collection Includes), so loading N children does not copy the array N times.
- Model validation: a collection navigation whose declared type cannot be added to (array, `IEnumerable<T>`,
  `IReadOnly*<T>`) and that has no setter, init accessor or backing field is a model error ("The collection navigation
  'X.Kids' of type 'IReadOnlyList<Kid>' cannot be loaded: ... Add a setter (it can be private), back it with a field named
  '_kids', or declare it as ICollection<Kid> or List<Kid>."). A mutable declared type without setter that is null at run
  time fails with "the collection navigation 'X.Kids' is null and has no setter or backing field".

**Decision:** replace non-mutable instances when a setter or backing field exists, fail at model validation otherwise
(user decision).

**Docs to update:**
- `docs/PRD.md` REL-2/REL-3 (collection navigation shapes): list the shapes above and the replace/validation rules.
- `docs/PRD.md` §11 (differences from EF Core): EF Core adds to an existing collection and throws when it is read-only
  or an array; EF Micro replaces such a collection through the setter or backing field. EF Core creates `HashSet<T>` for
  `ICollection<T>`/`IEnumerable<T>`/`IReadOnlyCollection<T>` navigations; EF Micro creates `List<T>` (unchanged).
- `docs/ARCHITECTURE.md` §8 (generated code): the generated collection factory is used by Include fix-up.
- Internal `NavigationCollections.Populate` (unused) was replaced by `NavigationCollectionAccessor`; no public API change.

## G-2 NativeAOT: collection projections of any value type

**Behavior now.** The source generator registers every value type that a query expression may project into a
collection: inside each lambda converted to `Expression<T>` and each query expression over `IQueryable<T>`, the element
type of every sequence-typed subexpression that is an accessible value type (enums, `short`, `long?`, `DateOnly`,
structs, ...). It emits one file per assembly, `EfMicro.CollectionElements.g.cs`, with a `[ModuleInitializer]` calling
`GeneratedCodeRegistry.RegisterCollectionElement<T>()` per type (new public, `EditorBrowsable(Never)` API). The static
calls make NativeAOT compile `List<T>`/`HashSet<T>` code for those types. At run time `CollectionFactory` uses the
registered code; reference types still use `MakeGenericMethod` over shared canonical code (suppression kept, with a
corrected justification, reference types only); unregistered value types use `MakeGenericMethod` only under
`RuntimeFeature.IsDynamicCodeSupported` (JIT, `[RequiresDynamicCode]` method); under NativeAOT they fail when the query
is compiled with: "cannot create a collection of 'X' under NativeAOT ... Project the elements into a class ... or call
GeneratedCodeRegistry.RegisterCollectionElement<X>() at startup." The incorrect IL3050 suppression and the old hard-coded
list of nine element types are gone. `CollectionFactory` now lives in `Query/Execution/CollectionFactory.cs`.

**Verified locally:** `dotnet publish samples/Rarugitu.EfMicro.AotSample -c Release -r linux-arm64` has no warnings; the
binary passes against PostgreSQL 15, including the new section "Collections of enums, short, long? and DateOnly" (a list
of an enum, lists of `short` and `long?` in a split query, a set of `DateOnly` from a correlated subquery). With the
generator output disabled the same binary fails with the message above (repro of the missing native code).

**Decision (revised by the orchestrator, commit "G-2: Keep common value types compiled in for NativeAOT"):** common
value types are compiled into the runtime with direct generic instantiations (no `MakeGenericMethod`), with their
`Nullable<T>` forms: `bool`, `byte`, `short`, `int`, `long`, `float`, `double`, `decimal`, `Guid`, `DateTime`,
`DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `char` (`CollectionFactory.CompiledIn`). So NativeAOT does not
regress for query expressions built at run time. The generator registers only the other value types (enums, user
structs, other BCL structs) and skips the compiled-in ones (`CollectionElementExtractor.IsCompiledIn`, kept in sync).
Under NativeAOT, a collection projection of an enum or user struct in a query expression built at run time (not seen by
the generator) needs `RegisterCollectionElement<T>()` or a projection into a class. The local AOT publish was not rerun
for this change (direct instantiations only); CI's AOT sample run covers it: its `short`, `long?` and `DateOnly`
collections now use the compiled-in code, its enum collection the generated registration.

**Docs to update:**
- `README.md` "NativeAOT notes": collections of enums or user structs projected from query expressions built at run
  time need `GeneratedCodeRegistry.RegisterCollectionElement<T>()` (or project into a class); common value types (list
  above) always work.
- `docs/ARCHITECTURE.md` §8 (generated code contract): add the collection element registrations (value types other than
  the compiled-in common ones).
- `docs/PRD.md` §9 / D-18 (no AOT warnings, every V1 feature runs under AOT): value-type collection projections are now
  covered by the AOT sample.
