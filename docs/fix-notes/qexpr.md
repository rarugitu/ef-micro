# Fix notes: qexpr (expression translation and operators)

Notes for the docs agent: per task, the doc changes needed, the behavior decisions and the differences from EF Core
(PRD §11). Tests live in `tests/Rarugitu.EfMicro.Tests/Fixes/Qexpr/` (SQL text, both providers) and
`tests/Rarugitu.EfMicro.IntegrationTests/Fixes/Qexpr/` (PostgreSQL locally, SQL Server in CI).

## Q-4 Operator precedence

- **Behavior:** binary operands are parenthesized from each dialect's real precedence. PostgreSQL (the base generator):
  unary minus, then `* / %`, then `+ -`, then every other operator (`&`, `|`, `#`, `||`, prefix `~`) at one level.
  T-SQL (`SqlServerQuerySqlGenerator.GetPrecedence`): `~`, then `* / %`, then unary and binary `+ -` with `& ^ |` at
  one level. A right operand keeps its parentheses unless it is the same associative operator (logical, bitwise,
  string concatenation, integer `+`/`*`; floating-point and decimal arithmetic is not associative, so it keeps them).
  Mixed arithmetic/bitwise operands at one level (T-SQL) are always parenthesized. The operand of a prefix operator
  (`-`, `~`) is parenthesized unless atomic; a negative literal is never written after `-` (it would start a `--`
  comment) and on SQL Server is parenthesized like a unary minus.
- `~x` now keeps the store type of `x` (it had no type mapping: "there is no store type for values of type 'Int32'",
  the `~n.I` item of Q-14).
- **Docs:** none beyond the changelog; ARCHITECTURE §6 may mention that the SQL generator's precedence table is per
  dialect (`QuerySqlGenerator.GetPrecedence` is the provider hook).
- **Tests:** a property-style test renders 400 random integer trees per dialect, parses the SQL back with the dialect's
  precedence and compares with C#; the PostgreSQL integration test runs 200 random trees against the database (the
  same test runs on SQL Server in CI).

## Q-5 XOR on PostgreSQL

- **Behavior:** integer `^` renders `#` on PostgreSQL (`^` is exponentiation there) and `^` on SQL Server. `bool ^ bool`
  stays `<>`. While testing, `bool? ^ bool?` in a projection returned `false` instead of C#'s `null`: the lifted form is
  now typed `bool?`, so PostgreSQL projects the comparison itself and SQL Server renders
  `CASE WHEN p THEN 1 WHEN NOT (p) THEN 0 END` (no ELSE) for any `bool?` predicate used as a value.
- **Docs:** providers.md (when written, D-19): `^` on integers is XOR on both providers.

## Q-6 GetValueOrDefault()

- **Behavior:** `x.GetValueOrDefault()` is `COALESCE(x, <default(T)>)` for every mapped value type: the default is
  written through the column's mapping and value converter (enums, strongly typed ids, `DateOnly`, `Guid`, `TimeSpan`,
  …). A default `DateTime` is written as UTC (equal in C#; PostgreSQL's timestamptz accepts nothing else). When the
  default cannot be written (no store type, a converter that rejects it, `default(char)` '\0' in a text column) the
  query fails with the standard translation error and the hint to use `GetValueOrDefault(value)` or `??`. Never
  `COALESCE(x, NULL)`.
- **Docs:** providers.md (D-19): `GetValueOrDefault()` and `GetValueOrDefault(value)` on nullable value types.

## M-1 Widening conversions of converted small types

- **Behavior:** properties the provider stores through a built-in casting converter (PostgreSQL: byte/sbyte in
  smallint, ushort in integer, uint in bigint, char in a one-character string; SQL Server: sbyte in smallint, ushort in
  int, uint in bigint, char in nvarchar(1)) now work where C# widens them to int. Comparisons strip the C#-inserted
  `(int)x` and compare in the store type (`"B" > 16`, `[Grade] = N'B'`, `"SB" < @p`), so indexes stay usable; the
  other side keeps its own type (numbers compare by value) or, for a char column, becomes a char literal/parameter.
  Arithmetic, projections and aggregates (`Sum(n => n.B)`, `Average`) CAST the store value to the target type; a char
  stored as text converts to its code with `ascii(x)` (PostgreSQL) / `UNICODE(x)` (SQL Server). A captured `char`
  compared with a number (`n.I == c`) is sent as its code. The converters are now `RuntimeConverters.CastingConverter`
  so the translator can recognize them; value-converted properties with other converters still throw the
  "cannot be cast" translation error.
- **EF Core difference (PRD §11):** char comparisons (`==`, `<`, …) run in the store type, so they follow the column's
  collation like string comparisons (case-insensitive on SQL Server's default collation: `n.Grade == 'b'` matches 'B').
- **Docs:** providers.md / mapping docs (D-19): small integer types and char are queryable like other numbers/strings;
  the collation note for char comparisons.

## Q-7 Ordering enums stored as text

- **Behavior (PRD §11 "Ordering comparisons on enums stored as strings compare names | Rejected", `docs/PRD.md:436`):**
  `OrderBy`/`OrderByDescending`/`ThenBy`/`ThenByDescending` keys (also members of an anonymous key) and `Min`/`Max`
  over an enum stored as text throw the standard translation error ("the enum is stored as text, so the database would
  order by the names alphabetically …"), like `<`/`>` already did. In a final projection the aggregate is not sent to
  SQL: over a loaded collection navigation (`d.Refs.Max(r => r.Status)`) it falls back to client evaluation with C#
  semantics, as for any untranslatable projection; over a group or a correlated subquery the query fails to translate
  (the message is the general projection error).
- **Docs:** the PRD §11 row already says "Rejected"; it should also name ordering and Min/Max, not only comparisons.
  Mapping docs on `HasConversion<string>()` for enums: ordering and Min/Max are rejected.

## Q-8 Required navigations to filtered entities

- **Behavior (PRD REL-2, EF Core):** a required reference navigation (on the dependent, required FK) whose target has a
  query filter is now an INNER JOIN to the filtered derived table, so a dependent whose principal is filtered out is
  filtered out too, in projections, filters, aggregates and `Include`. Before, it was a LEFT JOIN and the required
  navigation came back null. Optional navigations and principal-to-dependent references stay LEFT JOIN.
- **EF Core difference (PRD §11):** EF Micro adds the reference join to the query it is used in, so when the
  navigation is used after `Skip`/`Take` (`q.OrderBy(…).Take(10).Select(r => r.Doc.Title)`, `…Take(10).Include(r => r.Doc)`)
  the filtered INNER JOIN applies before the paging and pages stay full; EF Core joins after the paging (pages may be
  short). No model-build warning is emitted (EF Core logs "required end of a relationship with a query filter"); the
  optional warning was not added because model building has no logger.
- **Tests changed:** `PostgreSqlQuerySqlTests`/`SqlServerQuerySqlTests.Navigation_chain_in_projection_to_a_filtered_entity`
  (now INNER JOINs) and `LibraryQueryTests.Navigations_in_where_select_orderby_and_aggregates` /
  `Branching_and_deep_ThenInclude_including_many_to_many` (reviews of filtered books are no longer returned with a null
  `Book`).
- **Docs:** query filters docs (FLT) and REL-2: say that required navigations to filtered entities filter the
  dependents out (and recommend making the relationship optional when that is not wanted).
