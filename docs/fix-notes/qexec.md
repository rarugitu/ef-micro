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
