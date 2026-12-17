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
- **Paging (fixed in the follow-up "Q-8: Page before joining a filtered required navigation"):** the filtered INNER
  JOIN removes rows, so it applies to the query's result rows, as in EF Core: when the navigation is used after
  `Skip`/`Take`, a set operation or `Distinct` (`q.OrderBy(…).Take(10).Select(r => r.Doc.Title)`,
  `…Take(10).Include(r => r.Doc)`), the query is pushed down to a derived table first (as Join/SelectMany are, Q-1),
  so the page is taken first and rows whose principal is filtered out are then dropped: pages can be short. The first
  Q-8 commit joined inside the paged query, so `Take(2)` returned rows from beyond the page (ids [1, 3] instead of [1]).
  `Where` and `OrderBy` after paging already pushed down. Included collections: an element whose included required
  principal is filtered out is dropped inside the collection's query, after the collection's own page (filtered
  Include), in single and split queries alike (single queries used to keep it with a null navigation, because the
  element is LEFT JOINed). That reference is then joined a second time outside the collection, to read its values.
  Optional navigations are LEFT JOINs, which keep every row, so they are still joined directly to a paged query (same
  rows either way).
- **EF Core difference (PRD §11):** none for row selection. No model-build warning is emitted (EF Core logs "required
  end of a relationship with a query filter"); the optional warning was not added because model building has no logger.
- **Tests changed:** `PostgreSqlQuerySqlTests`/`SqlServerQuerySqlTests.Navigation_chain_in_projection_to_a_filtered_entity`
  (now INNER JOINs) and `LibraryQueryTests.Navigations_in_where_select_orderby_and_aggregates` /
  `Branching_and_deep_ThenInclude_including_many_to_many` (reviews of filtered books are no longer returned with a null
  `Book`).
- **Docs:** query filters docs (FLT) and REL-2: say that required navigations to filtered entities filter the
  dependents out, after paging (a page can come back short), and recommend making the relationship optional when that
  is not wanted.

## Q-11 Expressions that failed in the database

- `bool? & bool?` / `bool? | bool?`: SQL's three-valued AND/OR (the same truth table as C#'s lifted operators), typed
  `bool?`; as a value, PostgreSQL projects the predicate and SQL Server uses `CASE WHEN p THEN 1 WHEN NOT (p) THEN 0 END`.
- Date and time arithmetic: PostgreSQL translates `DateTime ± TimeSpan`, `DateTime - DateTime`, `TimeSpan ± TimeSpan`
  (and the DateTimeOffset forms) with each operand in its own store type (interval) and the result read as `TimeSpan`
  when it is one. SQL Server has no interval type: outside the final projection these are translation errors (hint:
  `AddDays`… or `(a - b).TotalDays`…); in the final projection they are computed on the client as usual.
  `TimeSpan.TotalDays/TotalHours/TotalMinutes/TotalSeconds/TotalMilliseconds` translate on both providers, for a
  TimeSpan value and for a date difference `(a - b).TotalX`: PostgreSQL `date_part('epoch', x) / n`; SQL Server
  `CAST(DATEDIFF_BIG(microsecond, b, a) AS float) / 1e6 / n` (a `time` value from '00:00:00'). Also covers the Q-14
  "date differences" item. SQL Server differences are counted in microseconds (sub-microsecond ticks are dropped).
- `List<DateTime>` with Local/Unspecified values in `Contains`: not changed here; the types agent's D-23 (cf0e196 on
  `curly-types`) applies the timestamptz Kind rules to collection elements.
- `Min`/`Max` of `bool`: PostgreSQL `bool_and`/`bool_or`; SQL Server `CAST(MIN/MAX(CAST(x AS tinyint)) AS bit)`.
  `Min`/`Max` of `Guid` and `byte[]` are translation errors (no MIN/MAX of uuid in PostgreSQL or of uniqueidentifier in
  SQL Server, and the database order differs from .NET's).
- SQL Server subqueries in aggregates and GROUP BY (Msg 130/144): an aggregate over a query whose value is a subquery
  (`db.X.Sum(x => x.Items.Count)`, also correlated) is computed from a derived table; a subquery in a GROUP BY key or
  in an aggregate over group rows is a translation error. New provider flag
  `DatabaseProvider.SupportsSubqueriesInAggregates` (virtual, true; false on SQL Server). PostgreSQL is unchanged.
- A failing aggregate over a group in a projection now reports its own reason (it used to fall back to client
  evaluation and fail with "groups cannot be returned from a query").
- **Docs:** providers.md (D-19): interval arithmetic and Total* support per provider; SQL Server limits (no interval
  arithmetic in SQL, no subqueries in GROUP BY keys or group aggregates); bool Min/Max; Guid Min/Max rejected.
  ARCHITECTURE §7 provider SPI: the new `SupportsSubqueriesInAggregates` flag and the `SqlExpressionFactory` hooks
  `DateArithmetic`, `DateDifferenceSeconds`, `IntervalSeconds`, `CharCode` (M-1).
- **EF Core differences (PRD §11):** EF Core pushes GROUP BY subquery keys down on SQL Server; EF Micro rejects them.

## Q-12 Results that differed from C#

- **Fixed:**
  - `x + enum`, `enum.ToString()`: an enum stored as its name (`HasConversion<string>()`) is the column; an enum stored
    as a number becomes `CASE x WHEN 0 THEN 'Bronze' … ELSE CAST(x AS text) END` (undefined values give the number,
    as in C#). `[Flags]` enums and enums with other value converters are translation errors in SQL (the final
    projection still evaluates them on the client).
  - `x + bool`, `bool.ToString()`: `CASE WHEN b THEN 'True' ELSE 'False' END` (`bool?`: NULL → '' in concatenation and
    `ToString()`, as in C#). `x + 'c'` (a char literal) works (was "the constant has no type mapping", Q-14 item);
    `char.ToString()` of a char column translates.
  - `(char)n` → `chr(n)` (PostgreSQL) / `NCHAR(n)` (SQL Server), also usable in comparisons with char columns.
  - `g.Select(x => x.Nullable).Distinct().Count()` in a group: `COUNT(DISTINCT x) + MAX(CASE WHEN x IS NULL THEN 1 ELSE 0 END)`
    (null counts as a value, as in LINQ; with a filter the indicator only counts filtered rows).
  - `(int)decimal`, `(long)decimal`, `(int)double`… truncate on PostgreSQL (`CAST(trunc(x) AS integer)`); SQL Server's
    CAST already truncates.
  - `Convert.ToInt32/64/16/Byte(decimal|double|float)` rounds half to even on both providers, as .NET does
    (`CASE WHEN ABS(x - TRUNC(x)) = 0.5 THEN 2 * ROUND(x / 2) ELSE ROUND(x) END`); it used to truncate on SQL Server
    and round half away from zero for decimals on PostgreSQL.
  - SQL Server `IndexOf(nonConstant)`: `CASE WHEN DATALENGTH(@p) = 0 THEN 0 ELSE CHARINDEX(@p, x) - 1 END`
    (DATALENGTH because `'' = ' '` in T-SQL).
- **Documented, not changed (PRD §11; EF Core behaves the same):**
  - `Trim()`/`TrimStart()`/`TrimEnd()` remove spaces only (`btrim`/`ltrim`/`rtrim`, `LTRIM(RTRIM())`), C# removes all
    Unicode white space.
  - SQL Server `string.Length` is `LEN`, which ignores trailing spaces.
  - Joins on anonymous composite keys compare members with `=`, so a NULL member never matches (LINQ to Objects
    matches null with null).
  - (Not in the task list, noticed while testing) `Math.Round(x)` rounds half away from zero in both databases; .NET
    rounds half to even by default.
- **Docs:** providers.md (D-19) function table: enum/bool to text, `(char)n`, Convert.ToInt32 rounding; PRD §11 rows for
  the documented differences above.

## Q-14 Missing translations and poor messages

- **Translated now (both providers):**
  - `string.Compare(a, b)`, `a.CompareTo(b)`: `CASE WHEN a = b THEN 0 WHEN a < b THEN -1 ELSE 1 END`, with C#'s nulls
    (null sorts first, two nulls are equal) when a side is nullable. Order follows the column collation, like `<`/`>`
    on strings. Overloads with `ignoreCase`/culture are not translated.
  - `char` overloads: `Contains/StartsWith/EndsWith(char)` (LIKE with an escaped one-character pattern; a captured char
    becomes a derived parameter), `IndexOf(char)`, `Replace(char, char)`, `Trim(char)` (`btrim(x, 'c')` /
    `TRIM('c' FROM x)`, SQL Server 2017+). `TrimStart/TrimEnd(char)` translate on PostgreSQL (`ltrim`/`rtrim`);
    SQL Server needs 2022's `LTRIM(x, chars)`, so there they are evaluated on the client in the final projection and
    are a translation error elsewhere. `Trim(params char[])` with several chars is not translated.
  - `s[i]` → `substring(s, i + 1, 1)` cast to the char mapping.
  - `ToUpperInvariant`/`ToLowerInvariant` → `upper`/`lower` (`UPPER`/`LOWER`).
  - `g.All(pred)` (also after `g.Where(...)`) in a group projection → `COUNT(CASE WHEN pred THEN NULL ELSE 1 END) = 0`
    (a NULL condition fails, as in C#).
  - A single-result subquery over another set used through its members
    (`db.Customers.First(c => c.Id == o.CustomerId).Name`) joins to the query of the outer row it is correlated with
    (LEFT JOIN LATERAL / OUTER APPLY). If it refers to rows of several outer queries, or none, the error now says it
    "is not correlated with the outer query" and suggests a fix.
  - Already fixed by earlier tasks: `c.Name + '!'` (Q-12), `~n.I` (Q-4), date differences `.TotalDays`/`TotalHours`/
    `TotalMinutes`/`TotalSeconds`/`TotalMilliseconds` (Q-11), `Sum` of byte (M-1).
- **Clear errors now:**
  - String methods with a `StringComparison` argument: "cannot be translated: the database compares text with the
    column's collation" with a hint (EF Core also rejects them).
  - `FindAsync(null)` → `ArgumentNullException`; `FindAsync(new object?[] { null })` → `ArgumentException` naming the
    key part (was a wrapped `NullReferenceException`).
  - `IgnoreQueryFilters(names)` with a name that no entity type in the query has as a filter name throws
    `InvalidOperationException` when the query is compiled, listing the named filters of the entity types in the query
    (checked after the plan, so filters applied by Include count). EF Core ignores unknown names silently.
- **Not translated, clear error kept:** `.ToArray()` in a collection projection ("arrays are not supported as collection
  projections. Use ToList() (or ToHashSet())"). Collections are created when the parent row is shaped and filled while
  later rows stream; an array would need the element count first, i.e. deferring the parent's construction in the
  shaper. EF Core supports it.
- **Docs:** providers.md (D-19) function table: Compare/CompareTo, char overloads, indexer, invariant casing,
  `Trim(char)` (SQL Server 2017+), `TrimStart/TrimEnd(char)` PostgreSQL only, `g.All`; README/querying docs: a
  correlated `First()` over another set in a projection; `IgnoreQueryFilters(names)` validates names (FLT-4 text);
  `FindAsync` argument exceptions.
- **EF Core differences (PRD §11):** unknown `IgnoreQueryFilters` names throw (EF Core ignores them); `.ToArray()`
  inside a projection is rejected (EF Core supports it); `TrimStart/TrimEnd(char)` not translated on SQL Server.

## M-10 Members of an optional struct complex type

- **Fixed:** for `Size? Opt`, `b.Opt.HasValue` is `NOT (Opt_W IS NULL AND Opt_H IS NULL)` (the same test as
  `b.Opt != null`), and `b.Opt.Value` binds to the struct over the same columns, so `b.Opt.Value.W` and
  `Select(b => b.Opt.Value)` work in filters, orderings and projections.
- **Behavior:** in a filter, `b.Opt.Value.W > 2` on a row without a value is NULL, so the row is excluded (C# would
  throw). In a projection, `b.Opt.Value` or `b.Opt.Value.W` of a row without a value throws the usual "the query
  returned NULL for ... of the non-nullable type" error (C# throws `InvalidOperationException` too).
- **Docs:** the complex types section (MAP complex properties): optional struct members are queryable through
  `HasValue`/`Value`.
- **EF Core differences:** none intended (filters follow SQL NULL semantics, as for other nullable members).

## Integration with S-5 (constants sent as parameters)

- Constants the translations add themselves stay literals (`IsInline`), via a new
  `protected internal SqlExpressionFactory.InlineConstant(...)` usable by provider factories: enum names in the
  `CASE` of `x + enum`/`enum.ToString()` and `'True'`/`'False'` (Q-12), the numbers of the round-half-to-even rule
  (Q-12), `'epoch'` in PostgreSQL `date_part` and `'00:00:00'` in SQL Server `DATEDIFF_BIG` (Q-11), the typed default
  of `GetValueOrDefault()` (Q-6), and the `''` of null-safe concatenation. The `COALESCE(SUM(x), 0)` zero uses the same
  helper.
- Values written in the query are parameters, like any other constant: a char in `Contains('e')`, `IndexOf('e')`,
  `Replace('e', 'E')`, `Trim('A')`, `n.Grade == 'B'`, and the LIKE pattern built from it.
- PostgreSQL literals of `DateTime`/`DateTimeOffset`/`DateOnly` `MinValue`/`MaxValue` are now `'-infinity'`/
  `'infinity'` (e.g. `DATE '-infinity'`), unless the `Npgsql.DisableDateTimeInfinityConversions` switch is set. Npgsql
  10 sends these values as parameters that way (checked against the database), so the inline default of
  `n.Day.GetValueOrDefault()` used to differ from `== default` sent as a parameter (no rows matched). EF Core's
  Npgsql provider renders the same literals. Edit in `NpgsqlTypeMappingSource.cs` (types area).
- **Docs:** providers.md PostgreSQL date/time section: MinValue/MaxValue are stored and compared as -infinity/infinity
  (Npgsql behavior), literals included.

## Noted, not fixed

- An uncorrelated subquery over a captured set inside a query (`db.Docs.First().Title`, `db.Customers.Count()` inside
  a `Select`) contains no lambda parameter, so parameter extraction evaluates it on the client: a separate synchronous
  query on every execution (and on `ToQueryString`). EF Core keeps query roots in the tree and translates a scalar
  subquery. Fixing it means blocking executing `Queryable` operators over context sets in
  `ParameterExtractor.Nominator` and, identically, in `QueryShapeCache.Analyzer` (a mismatch there risks plan reuse
  across different queries), then translating the uncorrelated single-result case; left for a separate task.
- `db.DocRefs.Distinct().Select(r => r.Doc.Title)` (noticed during Q-12) is correct after qshape's fix: DISTINCT runs in
  a derived table before the join.

## SQL Server result types (CI follow-up)

- SQL Server reads each column as its SQL type, strictly: a value whose SQL type is wider than the CLR type's store
  type fails with `InvalidCastException`.
  - `IndexOf` over `nvarchar(max)`/`varchar(max)`: CHARINDEX returns `bigint` there; now `CAST(CHARINDEX(...) AS int)`,
    as EF Core does (only when the searched text has no length, i.e. max or unknown).
  - A literal in COALESCE or CASE next to a `tinyint`/`smallint`/`real` value (`n.OptB.GetValueOrDefault()`,
    `GetValueOrDefault(7)`, `n.OptS ?? 7`, `n.OptB.HasValue ? n.OptB.Value : (byte)0`): SQL Server types the
    result by its highest-precedence argument, so `COALESCE(tinyint, 0)` was an `int`. Such literals are now cast to
    the store type (`CAST(0 AS tinyint)`; on PostgreSQL `CAST(0 AS smallint)`/`CAST(0 AS real)`, harmless and keeps the
    column type). Applies to stores whose provider type is byte, sbyte, short, ushort or float.
- Checked, no change needed: UNICODE (int), DATEDIFF_BIG (cast to float), Min/Max of bool (cast back to bit), NCHAR
  (read as text), ROUND inside Convert.ToInt32 (cast to the target), LEN (already cast), Distinct counts (int).
- **Docs:** none beyond the provider function table (IndexOf over max text returns int as in EF Core).
