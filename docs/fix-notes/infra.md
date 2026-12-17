# Fix notes: infra (A-2, A-5)

Doc changes the docs agent must make, the behavior decisions taken, and differences from EF Core for PRD §11.

## A-2 Query caches evict instead of stopping at 10,000

- **Behavior:** each context type (strictly: each context type + provider + naming convention, one `ContextServices`)
  has three caches: query plans, query shapes (the front of the plan cache that skips parameter extraction) and
  `ExecuteUpdate`/`ExecuteDelete` plans. Each holds at most 10,000 entries (`PlanCache.MaxEntries`, not configurable).
  Beyond that the least recently used entries are evicted with a second-chance ("clock") scheme: a hit only sets a bit
  on the entry (no lock, no reordering); adding to a full cache takes a lock and replaces the first entry not used
  since the clock hand last passed it. New entries start unused, so a stream of one-off queries replaces other one-off
  queries before the queries in regular use. Evicted queries are compiled again the next time they run. Before: past
  10,000 entries nothing new was cached and every new shape was compiled on every execution, silently.
- **Warning:** event `20520` `Rarugitu.EfMicro.Query.QueryCacheFullWarning` (category `Rarugitu.EfMicro.Query`, level
  Warning), logged when a cache first has to evict, once per cache and logger factory (same pattern as the REL-5
  warning). Text: "The query plan cache of 'App.ShopDb' reached its limit of 10000 entries: from now on the least
  recently used entries are evicted and compiled again when they are used. This usually means that queries put changing
  values into the expression tree, for example with Expression.Constant(value) in dynamically built queries, instead
  of capturing them in variables, which become parameters." (cache names: "query plan", "query shape",
  "ExecuteUpdate/ExecuteDelete plan").
- **Metrics** (meter `Rarugitu.EfMicro`, names in `MicroDiagnosticNames`):
  - `rarugitu.efmicro.query.cache.entries` (`QueryCacheEntries`): observable up-down counter, unit `{entry}`, the
    current number of entries of each cache.
  - `rarugitu.efmicro.query.cache.misses` (`QueryCacheMisses`): counter, unit `{miss}`. A `query_plan` or `write_plan`
    miss compiles a plan; a `query_shape` miss runs parameter extraction (and then looks up the plan cache).
  - Tags on both: `rarugitu.efmicro.query.cache.kind` (`query_plan`, `query_shape`, `write_plan`),
    `rarugitu.efmicro.context` (full name of the context type), `db.system.name`.
- **TagWith is no longer part of the cache key:** the `TagWith` text is extracted like a value (never sent as a SQL
  parameter) and the plan renders the `-- tag` comment lines in front of the statement per execution. The SQL text is
  unchanged (same comment lines, same sanitizing, same parameter names), but queries that differ only in their tags
  (request ids, user names in tags, ...) now share one plan and one shape. Same for `ExecuteUpdate`/`ExecuteDelete`.
- **Docs to update:**
  - ARCHITECTURE.md §6 (pipeline / plan cache, QRY-10): the caches are bounded at 10,000 entries per context type with
    clock (second-chance LRU) eviction; hits are lock-free; `TagWith` text is not part of the key and is rendered per
    execution.
  - PRD QRY-10 and the diagnostics documentation (`docs/diagnostics.md` or the DIA section): the warning event 20520 and
    the two metrics above, with their tags; advice to capture values in variables instead of building
    `Expression.Constant` nodes, because constants are part of the query shape.
  - PRD QRY-12 (TagWith): dynamic tag texts do not create new plans.
- **Differences from EF Core (PRD §11):** EF Core keeps compiled queries in a size-limited `MemoryCache` and evicts as
  well, but its `TagWith` argument is `[NotParameterized]`, so every distinct tag text is a separate cache entry; in EF
  Micro tags never create entries. EF Core has no equivalent of the "cache full" warning.
