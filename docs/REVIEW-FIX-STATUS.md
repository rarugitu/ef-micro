# Review fix status

Status of every task in [REVIEW-FIX-TASKS.md](REVIEW-FIX-TASKS.md) (the review of `b863a0d`, findings in [REVIEW-FINDINGS.md](REVIEW-FINDINGS.md)) after the fix round. Commits are listed as `git log --format='%h %s' c476234..HEAD` shows them. "Documented" means the behavior was kept and the docs now describe it; "not changed" means neither code nor docs were changed for that item.

Status as of 2026-12-17, after the fix run, an independent review of its fixes (see [below](#independent-review-of-the-fixes)) and a follow-up round on the partly fixed items with the owner's decisions (see [Follow-up round](#follow-up-round)).

## Tasks

### Q: queries

| ID | Status | Commits | Note |
|---|---|---|---|
| Q-1 | fixed | 0f22429 Q-1: Wrap paged, distinct, grouped and set-operation queries before joins | Also covers `Select` after `Distinct` and `SelectMany` forms. |
| Q-2 | fixed | 886060f Q-2: Run client projection code after the result's collections are read | Client code runs when the result's collections are complete (decided during the fix run), and since the owner's review only where it is allowed (QRY-8). |
| Q-3 | fixed | acb2a01 Q-3: Treat NULL as a value in row identifiers; 65d8646 Q-3: Test DefaultIfEmpty elements of a plain-table collection | |
| Q-4 | fixed | aca6d08 Q-4: Parenthesize binary operands from each dialect's precedence | |
| Q-5 | fixed | b0ac38b Q-5: Emit # for integer XOR on PostgreSQL | |
| Q-6 | fixed | 6943d5a Q-6: Use a typed default literal for GetValueOrDefault(); 47af301 Q-11, Q-12, Q-6: Keep synthesized constants inline after S-5; df72123 Q-6, Q-14: Cast SQL Server results to the CLR type's store type | Types without a writable default give a translation error with a hint. |
| Q-7 | fixed | 6102b0a Q-7: Reject ordering and Min/Max on enums stored as text | Rejected, not allowed (see decisions). |
| Q-8 | fixed | dec1c92 Q-8: Join required navigations to filtered entities with INNER JOIN; b385b4d Q-8: Page before joining a filtered required navigation; ed322ac Q-8: Join an included collection's filtered principal once | INNER JOIN applied to the result rows (after paging, as in EF Core; pages can be short); included elements dropped in single and split queries. No model warning. |
| Q-9 | fixed | 297a74f Q-9: Group by a derived-table column when the GroupBy key is constant; 08dede2 Q-9: Test constant GroupBy in correlated subqueries | |
| Q-10 | fixed | 33f0dda Q-10: Join collections as a derived table when their filter reads a join | Derived/lateral table. |
| Q-11 | fixed | 763abac Q-11: Translate or reject expressions that failed in the database; 47af301 | SQL Server: interval arithmetic and subqueries in GROUP BY keys or group aggregates are translation errors. |
| Q-12 | partially fixed, rest documented | 449c429 Q-12: Give C#'s results for enum and bool text, char codes, casts and counts; 47af301 | Documented in PRD §11: `Trim()` removes spaces only, SQL Server `LEN` ignores trailing spaces, null members of composite join keys never match, `Math.Round` midpoint rounding. |
| Q-13 | fixed | 9dc3490 Q-13: Keep the values of SQL Server OPENJSON lists | |
| Q-14 | fixed; rest by owner decision | 52b8822 Q-14: Translate missing string members, group All and correlated First; df72123; 85ee15b Q-14: Expect the SQL Server collation's IndexOf result in the char test; f3495a9 Q-14: Translate Trim with several characters; 13f3c7d Q-14: Translate ToArray in collection projections | `.ToArray()` in projections and `Trim` with several chars (both providers; `TrimStart`/`TrimEnd` with several chars on PostgreSQL) are translated. Not translated: `TrimStart/TrimEnd(char)` on SQL Server (needs SQL Server 2022; owner: leave untranslated), `Compare` overloads with culture or `ignoreCase` (EF Core doesn't translate them either). |

### S: security and silent data errors

| ID | Status | Commits | Note |
|---|---|---|---|
| S-1 | fixed | df1bab5 S-1: Rebind query filters that reach the context through closures or configurations; 3c97fe6 S-1: Inline captured queries in filters; find the context anywhere in captured objects | Captured queries and context sets in filters are subqueries with the executing context's values. Known limit: the search for a context behind a getter stops after 100,000 objects; arrays and collections are not searched. |
| S-2 | fixed | 82d216d S-2, G-4: Apply configuration classes per context and entity, once; beca651 S-2, G-4: Auto-apply only parameterless configurations, dedupe only those | Only classes without a constructor taking parameters are applied automatically; only a repeat of a generator-applied class is skipped. Left: a hand application the generator can't follow still lets the other automatic classes apply; a hidden direct `Configure` call runs a class twice; a hand application in one branch of a shared helper counts for every context. |
| S-3 | fixed | 8a03205 S-3: Keep every digit of SQL Server decimal parameters and casts; 5326c46 S-3: Select the type mapping from the configured store type | |
| S-4 | fixed | 1b254a0 S-4: Do not share a convention-matched FK property between navigations | |
| S-5 | fixed | 66e2ce3 S-5: Send constant values as parameters; 47af301; 118c6d4 S-5, A-2: Cache keys distinguish DateTime kind, offset and decimal scale | Constants are still part of the query shape, so each value gets its own plan (see A-2). |
| S-6 | fixed | 034b153 S-6: Render PostgreSQL interval literals with days; refuse out-of-range SQL Server time | |

### W: writes and transactions

| ID | Status | Commits | Note |
|---|---|---|---|
| W-1 | fixed | 19503f6 W-1: Keep InsertRangeAsync atomic in a TransactionScope when the connection is not enlisted | |
| W-2 | fixed | 36153bb W-2: Keep transactions usable after a failed write; detect PostgreSQL's silent rollback on commit; 3e2a2ec W-2: Probe a PostgreSQL transaction before commit only when it may be aborted; 155165a W-2: Never change the shared AtomicWrite.None; f481b41 W-2: Protect writes in a TransactionScope with a savepoint on PostgreSQL; a9292e1 W-2: Complete InsertAsync's savepoint before the executed hooks run; 6427b60 W-2: Roll back a TransactionScope whose PostgreSQL transaction a failed command aborted; 18e552e W-2: Keep a failed InsertRangeAsync out of a SQL Server TransactionScope; 80953bb W-2: Make no SQL Server range savepoint when distributed transactions are on | Set-based writes and queries get no savepoints. In a PostgreSQL scope, writes get savepoints and an aborted transaction rolls the scope back. In a SQL Server scope, `InsertRangeAsync` runs in a savepoint, so a failed range leaves none of its rows; after an error that ends the SQL Server transaction (conversion errors, `XACT_ABORT ON`; checked with `XACT_STATE()` only after a failure), the scope is rolled back, so later writes fail and completing it throws. With distributed transactions (SQL Server refuses savepoints, error 627/3933) a failed range rolls the scope back. |
| W-3 | fixed | c7d55df W-3: Take SQL Server write row counts from the statement, not ADO.NET; 44b76d5 W-6, W-3: Make two SQL Server integration fixtures run | |
| W-4 | fixed | edcfb55 W-4: Never use a busy transaction connection when disposing; end it when the operation ends | Dispose throws instead of waiting. |
| W-5 | fixed | e289e7a W-5: Parenthesise derived tables joined into ExecuteUpdate/ExecuteDelete | |
| W-6 | fixed | 09b32d4 W-6: Reject overlapping operations in one TransactionScope with the TX-3 error; 44b76d5; cee10ce W-6: Take the per-scope guard only for connections that enlist in the scope | `Enlist=false` connections are not guarded. |
| W-7 | fixed | d8508ae W-7: Increment version counters in ExecuteUpdateAsync | |
| W-8 | fixed | 269a1aa W-8: Wrap provider errors of ExecuteUpdate/ExecuteDelete in MicroUpdateException | |
| W-9 | fixed | 4acf796 W-9: Emit TagWith comments on ExecuteUpdate/ExecuteDelete | |
| W-10 | fixed | ff65706 W-10: Reject ExecuteUpdate/ExecuteDelete on keyless entity types | Blocked. |
| W-11 | documented | 50c846d W-11: Explain NOT NULL failures on keys treated as store-generated | Behavior kept (values of store-generated properties are never sent); the NOT NULL error now explains it; PRD §11. |
| W-12 | fixed | 784fa48 W-12: Keep key values out of concurrency messages without sensitive logging | |
| W-13 | partially fixed | f972d6a W-13: Check inserted row counts, name failing range rows, validate write filters; 5378aea W-13: UseTransaction sets CurrentTransaction; clear error for an unregistered caller transaction; f9f8140 W-13: Explain an unregistered caller transaction for every SQL Server operation; 0341ae4 W-13: Generate SQL Server-ordered GUID keys on SQL Server | Every SQL Server operation on a connection with an unregistered caller transaction gets EF Micro's error. Client-generated `Guid` keys are SQL Server-ordered on SQL Server (owner decision; `UseVersion7GuidKeys()` opts out; PostgreSQL keeps version 7; PRD MAP-10 changed). Documented only: version counters after a rollback, split queries without a transaction. The `DateTime` literal item is moot after S-5 and S-3 (values are parameters typed by the configured store type). |

### M: model and mapping

| ID | Status | Commits | Note |
|---|---|---|---|
| M-1 | fixed | a6c99e1 M-1: Query small types stored through widening converters | |
| M-2 | fixed | c450673 M-2: Fill or replace every collection navigation shape on Include | Replace when a setter or backing field exists, model error otherwise (decided during the fix run). |
| M-3 | fixed | fff58ee M-3: Ignore computed get-only properties by convention | |
| M-4 | fixed | c3c529f M-4: Find private setters and backing fields declared on base classes by reflection; 185c4e4 M-4: Generate accessors for members of generic and external base classes | |
| M-5 | fixed | f1d44ee M-5: Exclude classes marked [NotMapped] from the model | |
| M-6 | fixed | 6334106 M-6: Treat only System and System.* namespaces as BCL | |
| M-7 | fixed | 48c21e1 M-7: Report recursive complex types instead of expanding them forever | |
| M-8 | fixed | 2f7ab6c M-8: Reject unknown text in the bool/string converter and name the column | Keeps `"true"`/`"false"` (decided during the fix run). |
| M-9 | fixed | 56dd847 M-9: Pair self-referencing and one-sided [InverseProperty] relationships | |
| M-10 | fixed | 5bbed7d M-10: Query members of optional struct complex types | |
| M-11 | fixed | 60d341e M-11: Reject non-nullable constructor parameters for nullable properties | |
| M-12 | fixed | ea37d6d M-12: Fix smaller model issues: NULL strings, enum names, facets, abstract types; 6fe3c59 M-12: Name the column in scalar read errors, reject ~ and invalid facets | Scalar reads through a converter name the column (reads through typed getters, without a converter, still get the provider's error); `~x` on a converted non-integer column is rejected; precision and scale are validated per stored type; lengths are checked against provider limits (SQL Server maps longer lengths to `(max)`, as EF Core does). |

### G: generator, analyzers and packaging

| ID | Status | Commits | Note |
|---|---|---|---|
| G-1 | fixed | 5bec54c G-1: Keep the generator from breaking valid code; af82106 G-1: Suppress base types' diagnostics, don't name obsolete-error sets | New EFM1009. |
| G-2 | fixed | f7a8a78 G-2: Register value-type collection elements for NativeAOT from the generator; 96e2477 G-2: Keep common value types compiled in for NativeAOT; a4517f8 G-2: Register only nameable collection elements, with their suppressions | Query expressions built at run time need `RegisterCollectionElement<T>()` for enums and user structs (README). Element types nested in generic types or obsolete-as-error are not registered and fail under NativeAOT. |
| G-3 | fixed | f27714d G-3: Name nested types the way ILC resolves them in DynamicDependency | |
| G-4 | fixed | 82d216d S-2, G-4: Apply configuration classes per context and entity, once; beca651 | |
| G-5 | fixed | d6c674e G-5: Silence the REL-5 warning with AsSingleQuery and log it once per plan | |
| G-6 | fixed | 2426bed G-6: Stop analyzer false positives on Fluent configuration it can't see | |
| G-7 | fixed | 888b186 G-7: Report entity types from other assemblies that use reflection | New EFM1010. Not changed: under the JIT a domain assembly's module initializer may run after the model is built (partial registration plus reflection is used; it works). |
| G-8 | partially fixed | af662c4 G-8: Version the generator as its package and fix the packed README link | Not changed: `InternalsVisibleTo` for the test assemblies (owner: stay unsigned for now; strong-naming after 10.0.0 would be a binary breaking change); `PackageValidationBaselineVersion` to be set after 10.0.0 (RELEASING.md). |

### A: API and diagnostics

| ID | Status | Commits | Note |
|---|---|---|---|
| A-1 | fixed | 16f9040 A-1: Reject options built for another context type in the MicroContext constructor | DI registration unchanged. |
| A-2 | fixed | 1ddb13d A-2: Evict least recently used query plans instead of stopping at 10,000; 118c6d4; 37a0165 A-2, A-5: Document cache eviction, query timing and the API decisions | Plan, shape and write-plan caches evict (clock) at 10,000 entries; warning 20520 and cache metrics; `TagWith` text is no longer part of the key. Constants still are (S-5), compared with their `DateTime` Kind, offset and decimal scale. |
| A-3 | fixed | c81148f A-3: Run command interceptors for queries and set-based writes | |
| A-4 | fixed | ca6e1ab A-4: Depend on the driver majors EF Core 10 uses | Npgsql 10.0.4, Microsoft.Data.SqlClient 6.1.8, crypto pin removed. |
| A-5 | fixed; rest documented | 6e4f5d8 A-5: Query diagnostics: execution time, nested provider spans, SQL Server error numbers; 3b0c579 A-5: Reject queries mixing context instances; AsNoTracking no-op; factory registers the context; 37a0165 | Fixed: query log and duration use execution time (total time logged too), driver spans nest under EF Micro's, `SELECT <table>` names, SQL Server error numbers, mixed context instances rejected, `AsNoTracking()` no-op, `AddMicroContextFactory` registers the context. Kept and documented: non-generic `IQueryProvider` methods throw (better message), `IgnoreQueryFilters` scope, no `Entity(Type)`, no schema-only APIs, no SQL Server `DbDataSource` overload (PRD CTX-5 reworded). |

### R: release pipeline

| ID | Status | Commits | Note |
|---|---|---|---|
| R-1 | fixed (repository settings) | 6de2234 D-20, R-1: Make the nuget environment restriction a required setup step | The `nuget` environment accepts only `main` and `v*` tags (checked 2026-12-18). No required reviewers: optional, see RELEASING.md. |
| R-2 | partially fixed | 9472095 R-2: Pin CI actions by commit SHA and keep publish out of forks; c2883bf R-2: Run the NativeAOT sample against SQL Server in CI; 5bd0d55 R-2: Build the libraries with the .NET 10 SDK in CI; 5d62957 R-2: Document the SQL Server NativeAOT run and the SDK 10 build | SQL Server runs under NativeAOT in CI (the sample's SQL Server build exempts SqlClient's per-assembly IL2104/IL3053 summaries); the libraries and the sample build with the .NET 10 SDK in CI (SourceLink off there: SDK 10 rejects SHA-256 commit IDs). Not done: Dependabot (no SHA-256 repository support), per-commit concurrency for `main` (owner: leave), a `V*` tag ruleset (repository admin). |

### D: documentation

| ID | Status | Commits | Note |
|---|---|---|---|
| D-1 | documented | de9d182 D-22, D-1, D-3–D-9, D-17, D-18: Bring the PRD in line with the review fixes | Sample uses `IgnoreQueryFilters(["SoftDelete"])`; no `params` overload added. |
| D-2 | fixed | 54d260c D-2: Add BeginTransactionAsync(CancellationToken), as in EF Core; 4772e8c D-11–D-15: Bring ARCHITECTURE.md in line with the review fixes | |
| D-3 | documented | de9d182 | |
| D-4 | documented | de9d182 | Resolved by S-1. |
| D-5 | documented | de9d182; 4772e8c | Resolved by S-5. |
| D-6 | documented | de9d182 | Resolved by Q-7. |
| D-7 | documented | de9d182 | |
| D-8 | documented | de9d182; 4772e8c | |
| D-9 | documented | de9d182; 8f68f4f D-9: List the model validation checks in ARCHITECTURE §5 | |
| D-10 | documented | de9d182 | Interceptor XML docs were updated with A-3. |
| D-11 | documented | 4772e8c | |
| D-12 | documented | 4772e8c | Also the XML doc of `PartialUpdateSelector`. |
| D-13 | documented | 4772e8c | |
| D-14 | documented | 4772e8c | |
| D-15 | documented | 4772e8c | |
| D-16 | documented | 51ab6b3 D-16: Update diagnostics.md | |
| D-17 | documented | de9d182; 037a271 D-17, D-18, D-19: Bring the README in line with the review fixes | |
| D-18 | documented | de9d182; 037a271; 6de2234 | SQL Server under NativeAOT is stated as not run in CI. |
| D-19 | documented | 4ef79d3 D-19: Add providers.md; 6efe233 D-19: Add migrating-from-ef-core.md; 037a271; 32118cf D-19, D-22: Apply the qexpr follow-up notes | `SqlServerTranslators.cs` already pointed to providers.md. |
| D-20 | documented | 6de2234 | True since R-1 was done (2026-12-18). |
| D-21 | fixed | d798b88 D-21: Mark the benchmark numbers as stale; D-21: Re-run the benchmarks after the review fixes | Every benchmark, the cold start and `aot-size.sh` re-run at `bc6e657` (see the open items); the stale note is replaced by the new numbers. |
| D-22 | documented | de9d182; 32118cf | |
| D-23 | fixed | cf0e196 D-23: Apply PostgreSQL DateTime Kind rules on every path with one clear error; 4ef79d3 | Rules in providers.md. |

## Independent review of the fixes

Three reviewers checked the merged fixes: one for the generator and build, one for writes, transactions and the model, one for the query pipeline. They found 13 confirmed issues, all fixed:

| # | Area | Issue | Fix |
|---|---|---|---|
| 1 | Generator | Configuration classes that also have a constructor taking parameters were applied automatically through their parameterless constructor, although the application creates them with arguments. | beca651 S-2, G-4: Auto-apply only parameterless configurations, dedupe only those |
| 2 | Generator | The run-time de-duplication dropped legitimate user applications (a second instance with other arguments, a generic class applied twice). | beca651 |
| 3 | Generator | A base context's `OnModelCreating` counted as a hand application even when an override didn't call it, so the derived context lost the class entirely. | beca651 |
| 4 | Generator | Collection-element registration broke the build for element types nested in a generic type (CS0246), and for `[Experimental]` or obsolete element types (APP900, CS0619). | a4517f8 G-2: Register only nameable collection elements, with their suppressions |
| 5 | Generator | Generated code failed to compile for an `[Experimental]` base class (inherited accessors name it) and for a `MicroSet<T>` property marked `[Obsolete(error: true)]`. | af82106 G-1: Suppress base types' diagnostics, don't name obsolete-error sets |
| 6 | Transactions | The TX-3 guard in a `TransactionScope` also applied to `Enlist=false` connections, so streaming and updating rows threw. | cee10ce W-6: Take the per-scope guard only for connections that enlist in the scope |
| 7 | Transactions | The shared `AtomicWrite.None` stored the first failure (and its key values) for the process lifetime, written from many threads. | 155165a W-2: Never change the shared AtomicWrite.None |
| 8 | Transactions | On PostgreSQL a failed write in a `TransactionScope` aborted the scope's transaction, and completing the scope silently stored nothing. | f481b41 W-2: Protect writes in a TransactionScope with a savepoint on PostgreSQL |
| 9 | Transactions | An executed hook that threw after `InsertAsync` in a transaction undid the row on SQL Server but not on PostgreSQL. | a9292e1 W-2: Complete InsertAsync's savepoint before the executed hooks run |
| 10 | Model | A query captured in a filter was evaluated by the context that built the model: every context saw that context's tenants, and queries failed once it was disposed. | 3c97fe6 S-1: Inline captured queries in filters; find the context anywhere in captured objects |
| 11 | Model | A context held more than one object deep behind a getter in a filter was frozen silently. | 3c97fe6 |
| 12 | Queries | Plan and shape caches ignored `DateTime` Kind, `DateTimeOffset` offset and `decimal` scale, so a dynamically built predicate reused another constant's plan and value (wrong rows, wrong Kind checks). | 118c6d4 S-5, A-2: Cache keys distinguish DateTime kind, offset and decimal scale |
| 13 | Queries | The filtered required navigation's INNER JOIN was placed inside a paged query, so `Take(n)` returned rows from beyond the page; included elements with a filtered principal were kept with a null navigation in single queries. | b385b4d Q-8: Page before joining a filtered required navigation |

Found while fixing #8, not by a reviewer: a failed query, `ExecuteUpdate` or `ExecuteDelete` in a PostgreSQL `TransactionScope` also aborted the transaction silently (6427b60 W-2: Roll back a TransactionScope whose PostgreSQL transaction a failed command aborted). The limits the review left are under [Open items](#open-items).

## Decisions taken without the owners

The owner decided five items in the follow-up round (see [Follow-up round](#follow-up-round)); the rows they changed are marked "Owner:". Every other decision below was taken during the fix run, while the owners were away, by the orchestrating agent or the fix agents (the rows marked "Docs" by the docs agent). Owners to review each one; the alternative is what they can choose instead.

The owner went through the list on 2026-12-18 and kept the decisions, except that client code no longer runs unless it is allowed (Q-2, Q-11; PRD QRY-8).

| Item | Chosen | Alternative |
|---|---|---|
| Q-2 client code over collections | Run the client code once the result's collections are complete (buffering per result, PRD QRY-8). Owner: only where client evaluation is allowed. | A translation error for client code over collections. |
| M-2 collection shapes | Replace arrays and read-only collections through the setter or backing field; model error when there is neither; `List<T>` for interface types. | Fill only collections that can be added to, and reject the others at model validation. |
| M-8 `bool` stored as text | Keep `"true"`/`"false"`, reject unknown text. | Switch to EF Core's `"1"`/`"0"` for compatibility. |
| Q-7 string enums | Reject `OrderBy`, `Min`/`Max` and `<`/`>` on enums stored as text. | Allow ordering by name and document it. |
| Q-8 filtered required navigation | INNER JOIN, applied to the result rows after paging, as in EF Core (a first version joined before paging, see the independent review); no model warning, because model building has no logger. | Keep LEFT JOIN, document in §11, add a model warning; or join before paging so pages stay full. |
| Q-10 filtered Include with a navigation | Join the collection as a derived/lateral table. | Reorder joins, or reject. |
| Q-11 SQL Server limits | Reject interval arithmetic and subqueries in GROUP BY keys or group aggregates. Owner: also in the final projection, unless client evaluation is allowed. | Emulate with `DATEADD`/`DATEDIFF` chains or derived tables (EF Core pushes GROUP BY subqueries down). |
| Q-12 per item | Fix enum/bool text, char codes, casts, distinct counts, `Convert` rounding, SQL Server `IndexOf`; document `Trim`, `LEN`, composite-key nulls, `Math.Round`. | Fix the documented ones too (costly; EF Core behaves the same). |
| Q-14 `.ToArray()` in projections | Owner: translate it (13f3c7d; elements read into a list, the array built once the result's collections are complete, as Q-2). | Keep the clear error. |
| Q-14 unknown `IgnoreQueryFilters` names | Throw. | Ignore silently, as EF Core does. |
| S-1 filter binding | Rebind by value (the building instance) through closures, configuration classes and `object`-typed chains; unreachable chains are model errors. Captured EF Micro queries are inlined as subqueries; `IEnumerable<T>`-typed ones are model errors; the object-graph search gives up after 100,000 objects. | Rebind by static type, as EF Core does; reject captured queries in filters; a fixed search depth. |
| S-2 configuration classes | Option (a): apply automatically per context and entity type, only classes without a constructor taking parameters; skip entity types configured by hand (up to 3 helper calls deep; base contexts only when overrides call base); skip only repeats of generator-applied classes at run time; EFM1011 for type-parameter sets. | Option (b): opt-in through `ApplyConfigurationsFromAssembly()` handled by the generator; or auto-apply every class with a run-time de-duplication (the first version, which dropped legitimate user applications). |
| S-3 decimals | Widen parameters to the value's digits; no model-build warning for unconfigured `decimal(18,2)`; `datetime2(n)` parameters sent with 7 digits; `money` as `decimal`; unknown PostgreSQL store types sent untyped. | Use the column facets for parameters (SqlClient drops digits), warn on unconfigured decimals. |
| S-5 inline constants | Parameters for `string`, `char`, `byte[]`, date/time types, `Guid`, `decimal`; literals for `null`, `bool`, numbers, enums, the empty string and synthesized constants. Constants stay in the shape key. | Parameterize every constant, or remove constants from the shape key. |
| W-2 savepoints | One savepoint per entity write in a transaction, and in a `TransactionScope` on PostgreSQL; none for set-based writes or queries; PostgreSQL commit check only when the transaction may be aborted. | One savepoint per range only, or savepoints for every command. |
| W-2 aborted PostgreSQL scope (tx agent, kept by the orchestrator) | After an operation on an enlisted connection fails, probe the transaction (`IsTransactionAborted(Async)`) and roll the ambient transaction back when it was aborted, so completing the scope throws `TransactionAbortedException`. | Document only (completing the scope silently commits nothing). |
| W-4 dispose during an operation | Throw, detach the transaction, roll it back when the operation ends. | Wait for the operation (can hang on an undisposed enumerator). |
| W-7 version counters | `ExecuteUpdateAsync` increments them unless set explicitly. | Document only. |
| W-10 keyless set-based writes | Block. | Allow and change the PRD. |
| W-11 explicit generated values | Keep: never send them; add a hint to NOT NULL errors. | Send non-default values as EF Core does (SQL Server `IDENTITY_INSERT`). |
| W-13 GUID keys on SQL Server | Owner: SQL Server-ordered GUIDs on SQL Server, as EF Core (0341ae4); `UseVersion7GuidKeys()` opts out; PRD MAP-10 changed. | Generate SQL Server-ordered GUIDs in the SQL Server provider (needs a MAP-10 change). |
| A-1 options of another context | Throw in the constructor (EF Core's behavior); DI registration unchanged. | Register non-generic options per context. |
| A-4 driver versions | Depend on Npgsql 10.0.4 and SqlClient 6.1.8 as minimum versions; remove the `Microsoft.Bcl.Cryptography` pin; driver majors follow the .NET major. | Keep Npgsql 11 / SqlClient 8 and document the conflict with EF Core 10. |
| G-2 NativeAOT collection elements | Common value types compiled into the runtime, the generator registers the others; runtime-built expressions need `RegisterCollectionElement<T>()` (orchestrator's revision). Element types generated code can't name (nested in a generic type, obsolete-as-error) are not registered. | Generator registration only (regresses runtime-built expressions), or a fixed list only (the original bug). |
| G-7 EFM1010 message | Ask for a context in the domain project; a bare package reference generates nothing. | Make a package reference enough (new feature). |
| G-7 module initializer order | Not changed. | Call `RuntimeHelpers.RunModuleConstructor` per module before falling back to reflection. |
| G-8 `InternalsVisibleTo` | Owner: keep, stay unsigned for now. | Sign now, or drop IVT in packed builds. |
| G-8 analyzer release header | `## Release 10.0.0` covers the alpha prereleases; at 10.0.0, add the unshipped rules (EFM1009–EFM1012) to that section (RELEASING.md). | A separate header per prerelease (the format rejects prerelease suffixes). |
| A-2 cache bounds | 10,000 entries per cache (not configurable), clock (second-chance LRU) eviction with lock-free hits, warning 20520 once per cache and logger factory, `TagWith` text out of the key. | A configurable size or `MemoryCache`; exact LRU; no warning; keep tags in the key. |
| A-5 query timing | Log and `db.client.operation.duration` use the execution time; the log line adds rows and total time, written when the reader closes. The interceptor's executed hook keeps the total time (A-3 contract). | Report total time only, or log two lines. |
| A-5 non-generic `IQueryProvider` | Keep `NotSupportedException`, with a message naming the generic methods. | Support it through runtime generic instantiation (not NativeAOT-safe). |
| A-5 mixed context instances | Throw before any SQL is sent (EF Core's behavior). | Document that the executing instance runs everything. |
| A-5 `AsNoTracking()` / `AsTracking()` | Add `AsNoTracking()` as a no-op; no `AsTracking()`. | Add neither, or both. |
| A-5 `AddMicroContextFactory` | Also register the context through the factory (EF Core 10's behavior). | Register the factory only. |
| A-5 `Entity(Type)`, schema-only APIs, SQL Server `DbDataSource` | Not added (not NativeAOT-safe; no schema creation; SqlClient has no `DbDataSource`); PRD CTX-5 reworded. | Add them (reflection-based `Entity(Type)`, schema APIs as ignored no-ops, a `DbDataSource` overload over SqlClient's generic wrapper). |
| Docs: D-1 | Fix the sample. | Add an `IgnoreQueryFilters(params string[])` overload. |
| Docs: D-21 | Mark numbers as last measured; no re-run in this round. | Re-measure now. |
| Docs: PRD §11 scope | List only real differences; behaviors that match EF Core (NULL into non-nullable strings, optional complex types, abstract types, enum names read ignoring case) are not §11 rows; split queries, rollback and insert filtering are under "Also worth knowing". | List every behavior change of the fix round in §11. |
| Docs: `Convert.ToByte` | providers.md lists it as translated on SQL Server only; the qexpr note said both providers, but `NpgsqlTranslators` has no `ToByte` (the code wins). | Add `ToByte` to the PostgreSQL translator. |

## Open items

- **R-2 (repository admin):** add `V*` to the two tag rulesets.
- **Query caches:** constants are still part of the query shape (S-5), so queries that build changing `Expression.Constant` values fill the caches; warning 20520 now says so.
- **Benchmarks:** re-run at `bc6e657` with the default job ([benchmarks.md](benchmarks.md#release-re-run-bc6e657)). Every PRD §9 target that can be measured passes except the cold start: 3.81× (in-process 125.6 ms vs EF Core's 479.0 ms) against 5×. After the cold-start work at `fb121dd` it is 4.23× (114.2 ms vs 483.1 ms), and 5.28× with EF Micro compiled ReadyToRun, an experiment that isn't shipped ([benchmarks.md](benchmarks.md#cold-start-work-fb121dd)). The owner dropped the 5× target as unreachable: the PRD now records the measured value instead of a ratio target. The core + PostgreSQL IL grew from 553.5 to 750.5 KiB with the fixes (target < 1 MB). Still to do: runs on CI hardware (PRD §13).
- **SQL Server:** the SQL Server image can't run in the development sandbox (arm64, not even under QEMU). Since 068a355 the integration tests also run against an existing server named by `EFMICRO_SQLSERVER_CONNECTION`; in the follow-up round the whole suite passed against SQL Server 2019 (the minimum supported version) on the owner's machine, in addition to 2022 in CI. Before that, CI was the only confirmation for `SqlServerRowCountIntegrationTests` (W-3), `SqlServerGeneratedKeyIntegrationTests` (W-11), `SqlServerInsertResultIntegrationTests` (W-13), `SqlServerInterceptorCoverageTests` (A-3), `SqlServerStoreTypeTests` (S-3), the OPENJSON path of the long-list tests (Q-13), the SQL Server random expression trees (Q-4), the qexpr SQL Server result-type follow-up (df72123, 85ee15b), `SqlServerInfraDiagnosticsTests` (A-5: error number `208`, SqlClient command events under EF Micro's span), the SQL Server cases of `CapturedQueryFilterTests` (S-1) and `InfraConstantKeyTests` (S-5/A-2), and SqlClient 6.1.8 at run time (A-4).
- **NativeAOT:** the AOT sample runs against PostgreSQL and SQL Server in CI (R-2), and passed locally against PostgreSQL 15 and SQL Server 2019. The SQL Server build exempts SqlClient's upstream IL2104/IL3053 summaries.
- **From the independent review (known limits, not fixed):**
  - SQL Server, `TransactionScope`: fixed in the follow-up round (18e552e, 80953bb) and tested against SQL Server 2019. Promotion to a distributed transaction (MSDTC) can't be tested on Linux; that fallback is covered by unit tests only.
  - S-2: a hidden direct `x.Configure(builder)` call of an automatically applied class runs it twice; an `ApplyConfiguration` in one branch of a shared helper counts as a hand application for every context that calls the helper; hand applications the generator can't follow still let the other automatic classes apply.
  - S-1: the search for a context behind a getter gives up after 100,000 objects (then the value is treated as not holding the context, i.e. frozen); arrays and collections are not searched. Values a captured filter query holds as plain locals are fixed at model build, as in EF Core.
  - G-2: collection element types nested in a generic type or marked `[Obsolete(error: true)]` are not registered and fail under NativeAOT at run time.
  - Q-8: fixed in the follow-up round (ed322ac): the filtered principal is joined once.
- **Fixed with the Northwind tests (SQL Server):** a subquery in a `GroupBy` key is computed in a derived table (Q-11 rejected it); sums of `float` values, `long`/`byte`/`short` literals, constant or repeated orderings and more than 10 nested conditions no longer fail.
- **Fixed with the Northwind tests:** an uncorrelated subquery over a set inside a query (`db.Customers.Count()` in a `Select`) is now part of the statement; it used to run as a separate query.
- **Not fixed, noted:** `TrimStart/TrimEnd(char)` on SQL Server (owner decision).
- **After 10.0.0:** set `PackageValidationBaselineVersion` (G-8); move EFM1009–EFM1012 to `AnalyzerReleases.Shipped.md` at the release.
- **R-2:** Dependabot can't update action SHAs in a SHA-256 repository; per-commit concurrency for `main` was left by the owner (a queued `main` run can still replace an older queued one, skipping its prerelease).

## Follow-up round

On 2026-12-17 the owner asked for the partly fixed items to be finished and decided five open questions:

| Item | Owner's decision |
|---|---|
| Q-14 `.ToArray()` in projections | Implement it (13f3c7d). |
| Q-14 `TrimStart`/`TrimEnd(char)` on SQL Server | Leave untranslated (the functions need SQL Server 2022; 2019 is supported). |
| W-13 GUID keys on SQL Server | SQL Server-ordered GUIDs (0341ae4). |
| G-8 signing | Stay unsigned for now. |
| R-2 per-commit concurrency on `main` | Leave it. |

Commits of the round, besides those in the rows above: 068a355 Tests: Run SQL Server tests against an existing server; aba7d89 Tests: Clear only the dropped database's SQL Server pool (`SqlConnection.ClearAllPools()` in a fixture made a running `TransactionScope`'s connection leave its pool, so the scope's next operation needed a distributed transaction: the cause of an intermittent SQL Server scope test failure).
