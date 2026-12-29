# EF Micro providers

What each provider translates and how it maps .NET types to store types. This is the per-provider list that [PRD](PRD.md) QRY-4 and MAP-9 refer to. Anything not listed here has no SQL translation and is an error (QRY-8). In the final `Select` it can run on the client where that is allowed ([EFM1012](diagnostics.md#efm1012)).

| | PostgreSQL | SQL Server |
|---|---|---|
| Package | `Rarugitu.EfMicro.PostgreSql` | `Rarugitu.EfMicro.SqlServer` |
| Driver (10.x packages) | Npgsql 10.0.x (at least 10.0.4) | Microsoft.Data.SqlClient 6.1.x (at least 6.1.8) |
| Databases | PostgreSQL 15+ (CI: 15) | SQL Server 2019+ and Azure SQL (CI: SQL Server 2022) |
| Identifiers | `"Name"`, case-sensitive | `[Name]` |
| Paging | `LIMIT`/`OFFSET` | `TOP`, `OFFSET … FETCH` |
| Parameters per command | 65,535 | 2,100 |
| Rows per write batch (`MaxBatchSize`) | 42 (configurable) | 42 (configurable) |
| Row version (CON-1) | `xmin` system column, `uint` property | `rowversion`, `byte[]` property |

The driver majors follow the .NET major, as EF Core's providers do: the 10.x packages use the drivers EF Core 10 uses, so an application that also references EF Core 10 gets one driver version.

## Operators

| C# | PostgreSQL | SQL Server | Notes |
|---|---|---|---|
| `+ - * / %` on numbers | same | same | Parenthesized from each dialect's precedence. |
| `a + b` on strings | `\|\|` | `+` | A null operand counts as `''`, as in C#. A number is cast to text; an enum gives its name, a `bool` gives `True`/`False`, a `char` itself. On SQL Server the left side is cast to `nvarchar(max)` (`varchar(max)`) when the result could be longer than 4,000 (8,000) characters, where SQL Server cuts text without an error. |
| `&`, `\|` on integers | `&`, `\|` | `&`, `\|` | |
| `^` on integers | `#` | `^` | XOR on both (`^` is exponentiation in PostgreSQL). |
| `~x` | `~` | `~` | Keeps the store type of `x`. |
| `&&`, `\|\|`, `!`; `&`, `\|`, `^` on `bool` | `AND`, `OR`, `NOT`, `<>` | same | `bool?` operands use SQL's three-valued logic, which has the same truth table as C#'s lifted operators. |
| `==`, `!=` | C# null semantics (QRY-7) | same | `a = b OR (a IS NULL AND b IS NULL)`, simplified when a side cannot be null. |
| `<`, `>`, … on strings | collation order | collation order | Case-sensitive on PostgreSQL by default, case-insensitive on SQL Server's default collations. |
| `?:`, `??` | `CASE`, `COALESCE` | same | |
| `(int)d`, `(long)d` from `decimal`/`double`/`float` | `CAST(trunc(x) AS integer)` | `CAST(x AS int)` | Truncates, as C# does. |
| `(decimal)x` | `CAST(x AS numeric)` | integers: `decimal(3\|5\|10\|19\|20, 0)` by type; `float`/`double`: `decimal(38,18)` | No digits lost to a default scale. On SQL Server a double keeps its exact binary digits (`0.1` becomes `0.100000000000000006`). |
| `(char)n` | `chr(n)` | `NCHAR(n)` | |
| `(int)c` on a `char` column | `ascii(c)` | `UNICODE(c)` | |
| `DateTime ± TimeSpan`, `DateTime - DateTime`, `TimeSpan ± TimeSpan` (and the `DateTimeOffset` forms) | `interval` arithmetic, on `timestamp with time zone` values at UTC | not translated | SQL Server has no interval type: use `AddDays`… or `(a - b).TotalDays`… |
| `TimeSpan * n`, `TimeSpan / n`, `TimeOnly - TimeOnly` | not translated | not translated | Compute with `TotalSeconds`…. A `TimeOnly` difference counts forward across midnight in C#, but not in SQL. |

## Strings

| Member | PostgreSQL | SQL Server |
|---|---|---|
| `Length` | `length(x)` | `LEN(x)`, which ignores trailing spaces |
| `Contains(s)`, `StartsWith(s)`, `EndsWith(s)` (also the `char` overloads) | constant or parameter: `LIKE` with the wildcards escaped; column: `strpos(x, s) > 0`, `left(x, length(s)) = s`, `right(...)` | constant or parameter: `LIKE` with `%`, `_`, `[` escaped; column: `CHARINDEX(s, x) > 0`, `LEFT(x, LEN(s)) = s`, `RIGHT(...)` |
| `IndexOf(s)`, `IndexOf(c)` | `strpos(x, s) - 1` | `CHARINDEX(s, x) - 1`, cast to `int` over `max` text (where `CHARINDEX` returns `bigint`); a non-constant `s` gives 0 for `""` |
| `Replace(a, b)` (string or char) | `replace`; a null `b` is `''` | `REPLACE`; a null `b` is `''` |
| `Substring(i)`, `Substring(i, n)` | `substring(x, i + 1[, n])` | `SUBSTRING(x, i + 1, n)`, with `DATALENGTH(x)` for `n` when omitted |
| `s[i]` | `substring(s, i + 1, 1)` | `SUBSTRING(s, i + 1, 1)` |
| `ToUpper()`, `ToLower()`, `ToUpperInvariant()`, `ToLowerInvariant()` | `upper`, `lower` | `UPPER`, `LOWER` |
| `Trim()`, `TrimStart()`, `TrimEnd()` | `btrim`, `ltrim`, `rtrim` | `LTRIM(RTRIM(x))`, `LTRIM`, `RTRIM` |
| `Trim(c)`, `Trim('a', 'b', ...)` | `btrim(x, c)`, `btrim(x, 'ab...')` | `TRIM(c FROM x)`, `TRIM('ab...' FROM x)` (SQL Server 2017+) |
| `TrimStart(c)`, `TrimEnd(c)`, `TrimStart('a', 'b', ...)`, `TrimEnd('a', 'b', ...)` | `ltrim(x, c)`, `rtrim(x, c)`, with `'ab...'` for several characters | not translated (needs SQL Server 2022) |
| `string.IsNullOrEmpty(x)` | `x IS NULL OR x = ''` | same |
| `string.IsNullOrWhiteSpace(x)` | `x IS NULL OR btrim(x, E' \t\n\r') = ''` | `x IS NULL OR LTRIM(RTRIM(x)) = ''` |
| `string.Compare(a, b)`, `a.CompareTo(b)` | `CASE WHEN a = b THEN 0 WHEN a < b THEN -1 ELSE 1 END`, nulls first as in C# | same |
| `x.ToString()` (numbers, `Guid`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`; not `DateTime`) | `CAST(x AS text)`; on a nullable value type `COALESCE(…, '')`, as C# gives `""` for null | `CAST(x AS nvarchar(max))`, likewise |
| `e.ToString()` (enum), `b.ToString()` (`bool`), `c.ToString()` (`char`) | enum name (`CASE` over the names when stored as a number, the column when stored as text), `'True'`/`'False'`, the character | same |
| `MicroFunctions.Like(x, pattern[, escape])` | `x LIKE pattern` | same |

Not translated: overloads with `StringComparison` (a translation error: the database compares with the column's collation), `ignoreCase`/culture overloads of `Compare`, `Trim`/`TrimStart`/`TrimEnd` with a captured `char[]` (write the characters in the query), and `[Flags]` enums or enums with other value converters in `ToString()` and concatenation.

`Trim()` removes spaces only on both databases, while C# removes all Unicode white space. EF Core behaves the same. An empty `char[]` (`Trim(new char[] { })`) is `Trim()`, as in C#.

The characters of `Trim('a', 'b')` are sent as one string parameter (`@__0='ab'`, repeated characters once), like the character of `Trim('a')`. Which characters match follows the column's collation: SQL Server's default one ignores case, so there `Trim('a')` also removes `A`.

## Math and Convert

| Member | PostgreSQL | SQL Server |
|---|---|---|
| `Math.Abs`, `Floor`, `Ceiling`, `Sqrt`, `Pow` | `abs`, `floor`, `ceiling`, `sqrt`, `power` | `ABS`, `FLOOR`, `CEILING`, `SQRT`, `POWER` |
| `Math.Round(x)` | `round(x)` | `ROUND(x, 0)`; a `decimal` as `x + 0.0` |
| `Math.Round(x, n)` | `round(x, n)` (a `double` goes through `numeric`) | `ROUND(x, n)`; a `decimal` as `x + 0.0`, which leaves room for 999.99 to become 1000.00 |
| `Math.Truncate(x)` | `trunc(x)` | `ROUND(x, 0, 1)` |
| `Math.Max(a, b)`, `Math.Min(a, b)` | `GREATEST`, `LEAST` | `CASE WHEN a >= b THEN a ELSE b END` (SQL Server 2019 has no `GREATEST`) |
| `Math.Sign(x)` | `sign(x)::int` | `CAST(SIGN(x) AS int)` |
| `Convert.ToInt32`, `ToInt64`, `ToInt16`, `ToDecimal`, `ToDouble`, `ToBoolean`, `ToString` | `CAST` | `CAST` |
| `Convert.ToByte` | not translated | `CAST` |

`%` is translated for integers and `decimal`. For `double` and `float` it is a translation error, because neither database has it: write `x - y * Math.Truncate(x / y)`.

Integer division truncates as in C#, also for `ulong`, which is stored as a decimal: `div(a, b)` on PostgreSQL, `ROUND(a / b, 0, 1)` on SQL Server.

`MathF` and the static `decimal` methods translate like `Math`. `Convert.ToInt32` (and the other integer targets) from `decimal`, `double` or `float` rounds half to even, as .NET does. `Convert.ToString(bool)` gives `True`/`False`, and `Convert.ToString` of a null `Nullable<T>` gives `""`, as `ToString()` does. Between `bool` and the number types, PostgreSQL uses `x::int` and `x <> 0`. `Convert.ToDecimal` leaves a `decimal` as it is; on SQL Server it reads a `string` as `decimal(38,18)`. `Math.Round` follows the database: SQL Server and PostgreSQL `numeric` round half away from zero, while .NET rounds half to even by default.

## Date and time

| Member | PostgreSQL | SQL Server |
|---|---|---|
| `Year`, `Month`, `Day`, `Hour`, `Minute`, `Second`, `Millisecond`, `DayOfYear`, `DayOfWeek` (`DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`) | `date_part(...)`; `timestamp with time zone` values are read at UTC | `DATEPART(...)`, for time parts of a `date` on `CAST(x AS datetime2)`; `DayOfWeek` is `(DATEPART(weekday, x) + @@DATEFIRST - 1) % 7` |
| `DateTime.Date`, `DateTimeOffset.Date` | `date_trunc('day', x, 'UTC')`; `timestamp` and `date` columns: `date_trunc('day', x::timestamp)` | `CONVERT(date, x)` |
| `DateTimeOffset.UtcDateTime` | the value itself | `CONVERT(datetime2, x AT TIME ZONE 'UTC')` |
| `AddYears`, `AddMonths`, `AddDays`, `AddHours`, `AddMinutes`, `AddSeconds`, `AddMilliseconds` | `x + make_interval(...)`; days, months and years are added to a `timestamp with time zone` at UTC: `(x AT TIME ZONE 'UTC' + make_interval(...)) AT TIME ZONE 'UTC'`; a fractional amount is kept (`AddDays(1.5)` adds 36 hours) | `DATEADD(...)`; a fractional amount is added in whole milliseconds. A `date` operand (`x.Date`) is cast to `datetime2` for time parts, a `smalldatetime` for seconds, and `datetime`, `datetime2(0)` to `datetime2(2)` for milliseconds: `DATEADD` returns the type of its operand |
| `DateOnly.AddYears/AddMonths/AddDays` | as above, cast back to `date` | `DATEADD` |
| `TimeOnly.AddHours/AddMinutes` | as above | `DATEADD` |
| `span.TotalDays`, `TotalHours`, `TotalMinutes`, `TotalSeconds`, `TotalMilliseconds`, also `(a - b).TotalDays`… | `date_part('epoch', x) / n` | `CAST(DATEDIFF_BIG(microsecond, b, a) AS float) / 1e6 / n`; differences are counted in whole microseconds |

On PostgreSQL the members above do not depend on the session's `TimeZone`: `timestamp with time zone` values count in UTC, `timestamp` and `date` values as they are stored. A time computed from a `date` column (`x.Day.AddHours(1)`, `x.Day + span`) is a `timestamp`; it can be compared with a `DateTime` of any `Kind`, like the column.

On PostgreSQL, `DateTime`, `DateTimeOffset` and `DateOnly` `MinValue`/`MaxValue` are stored and compared as `-infinity`/`infinity`, in parameters (Npgsql's behavior) and in literals alike, unless the `Npgsql.DisableDateTimeInfinityConversions` switch is set. They compare and sort correctly, but have no parts: reading one in SQL (`x.At.Year`) or subtracting such a value (`x.End - x.Start`) fails for a row that holds one, and `x.At.AddDays(1)` or `x.At.Date` stays infinite. Exclude such rows in the query (`x.At != DateTime.MaxValue`), or store `null` for "no date".

`DateTime.Now`, `DateTime.UtcNow`, `DateTimeOffset.UtcNow` and other expressions that do not depend on a row are evaluated once each time the query runs, before it, and sent as parameters (this is not the client evaluation of EFM1012). EF Core translates `DateTime.Now`/`UtcNow` to the database clock (`now()`, `GETDATE()`); EF Micro uses the application's clock.

## Other members

| Member | PostgreSQL | SQL Server |
|---|---|---|
| `Guid.NewGuid()` | `gen_random_uuid()` | `NEWID()` |
| `flags.HasFlag(f)` | `(x & f) = f` | same; not for enums stored as text |
| `x.GetValueOrDefault()`, `x.GetValueOrDefault(v)` on nullable value types | `COALESCE(x, default)`, the default written through the column's mapping and converter | same |
| `x.HasValue`, `x.Value` on nullable value types and optional struct complex types | `IS NOT NULL`, the value | same |
| `list.Contains(x)` on a local collection (also a literal array) | `x = ANY (@p)` with one array parameter | `x IN (@p_0, …)`, padded to a power of two; a list that would bring the command to more than 2,000 parameters (always one of more than 1,024 values) is sent as one JSON array read with `OPENJSON` (database compatibility level 130 or higher) |
| `new[] { x.A, 5 }.Contains(y)`: an array or list written in the query with columns in it | `y = x.A OR y = 5` | same |
| `x.Equals(y)` | `=` with C# null semantics | same |

## Aggregates

| | PostgreSQL | SQL Server |
|---|---|---|
| `Count()`, `LongCount()` | `COUNT(*)::int`, `COUNT(*)` | `COUNT(*)`, `COUNT_BIG(*)` |
| `Sum(x)` | `COALESCE(SUM(x), 0)` | same |
| `Average(x)` | `AVG` over `double` (`decimal` stays `decimal`) | same |
| `Min(x)`, `Max(x)` | `MIN`, `MAX`; `bool`: `bool_and`, `bool_or` | `MIN`, `MAX`; `bool` through `tinyint` |
| `Select(x => x.N).Distinct().Count()` in a group | `COUNT(DISTINCT x)` plus 1 when a NULL is present, as LINQ counts null | same |
| `g.All(pred)` | `COUNT(CASE WHEN pred THEN NULL ELSE 1 END) = 0` | same |
| Aggregate over a subquery value (`db.X.Sum(x => x.Items.Count)`) | direct | computed from a derived table |

Rejected with a translation error: `Min`/`Max` of `Guid` and `byte[]` (the database order differs from .NET's), `Min`/`Max`/`OrderBy` over enums stored as text (they would order by name), and on SQL Server a subquery in an aggregate over group rows.

## Store types

The default store type for each .NET type (MAP-9). Enums use their underlying integer type unless converted. Types without a native column type go through a widening value converter; they work in comparisons, arithmetic, aggregates and `Contains` like the other numbers and strings.

| .NET type | PostgreSQL | SQL Server |
|---|---|---|
| `bool` | `boolean` | `bit` |
| `byte` | `smallint` (converted) | `tinyint` |
| `sbyte` | `smallint` (converted) | `smallint` (converted) |
| `short` | `smallint` | `smallint` |
| `ushort` | `integer` (converted) | `int` (converted) |
| `int` | `integer` | `int` |
| `uint` | `bigint` (converted); `xid` for the row version | `bigint` (converted) |
| `long` | `bigint` | `bigint` |
| `ulong` | `numeric(20,0)` (converted) | `decimal(20,0)` (converted) |
| `float` | `real` | `real` |
| `double` | `double precision` | `float` |
| `decimal` | `numeric`; `numeric(p,s)` with a precision | `decimal(18,2)`; `decimal(p,s)` with a precision (`HasPrecision(p)` alone gives scale 0) |
| `string` | `text`; `character varying(n)` with a max length (at most 10485760) | `nvarchar(max)`; `nvarchar(n)` with a max length up to 4000, `nvarchar(max)` above (keys: `nvarchar(450)`); `varchar` with `IsUnicode(false)` (up to 8000) |
| `char` | `character varying(1)` (converted) | `nvarchar(1)` (converted) |
| `Guid` | `uuid` | `uniqueidentifier` |
| `byte[]` | `bytea` | `varbinary(max)`; `varbinary(n)` with a max length up to 8000, `varbinary(max)` above (keys: `varbinary(900)`); `rowversion` for a row version |
| `DateTime` | `timestamp with time zone` (see below) | `datetime2` |
| `DateTimeOffset` | `timestamp with time zone` | `datetimeoffset` |
| `DateOnly` | `date` | `date` |
| `TimeOnly` | `time without time zone` | `time` |
| `TimeSpan` | `interval` | `time`: only 00:00:00 to 23:59:59.9999999 |

A `char` stored as text compares in the store type, so it follows the column's collation like a string: on SQL Server's default collation `n.Grade == 'b'` matches `'B'`.

`TimeSpan` on SQL Server: a span of 24 hours or more, or a negative one, throws `InvalidOperationException` before it is sent (as a parameter or a literal). Store longer spans through a converter, for example to ticks in a `bigint`. PostgreSQL `interval` holds any span; EF Micro never produces months.

Precision and scale: `HasPrecision`/`[Precision]` is accepted only where the store type takes a precision: `decimal` (precision and scale; at most 38 on SQL Server, 1000 on PostgreSQL), the date and time types with fractional seconds (`DateTime`, `DateTimeOffset`, `TimeOnly`, `TimeSpan`: 0 to 7 on SQL Server for `datetime2(n)`, `datetimeoffset(n)`, `time(n)`; 0 to 6 on PostgreSQL for `timestamp(n)`, `timestamptz(n)`, `time(n)`, `interval(n)`), and `float` (1 to 24) or `double` (25 to 53), since `float(n)` is `real` up to 24 and `double precision` above on both databases. Only `decimal` takes a scale. Anything else (a `string`, an integer, an enum, `Guid`, `DateOnly`) is a model error; for a property with a value converter the converter's provider type counts. EF Micro creates no tables, so only the `decimal` precision changes how values are sent; the others are accepted for models shared with EF Core migrations.

Lengths: a max length above SQL Server's limit (4000 for `nvarchar`, 8000 for `varchar` and `varbinary`) maps to `(max)`, as in EF Core. On PostgreSQL a max length above 10485760 (the largest `character varying(n)`) is a model error: leave it unset for `text`. A configured store type whose length the database rejects is a model error (`nvarchar(5000)`, `varbinary(9000)`, `char(max)` on SQL Server; `varchar(10485761)`, `character(0)` on PostgreSQL).

`decimal` on SQL Server: without a configured precision the column is assumed to be `decimal(18,2)`, as in EF Core. Parameters never lose digits: a value with more decimals than the mapping is sent with its own scale (`0.12345` as `decimal(18,5)`), so comparisons and arithmetic use the exact value, and a write is rounded by the database to the column's scale.

### `HasColumnType` and `[Column(TypeName)]`

The configured store type name is parsed (base name and facets; case and spacing are ignored) and selects the mapping and the parameter type. Its facets override `HasMaxLength`, `IsUnicode` and `HasPrecision`.

SQL Server:

| Store type | .NET type | Parameter sent as |
|---|---|---|
| `decimal(p,s)`, `numeric(p,s)`, `dec(p,s)`; `decimal` alone is `decimal(18,0)` | `decimal` | `decimal(p,s)`, widened to the value's digits |
| `money`, `smallmoney` | `decimal` | `decimal(19,4)`, `decimal(10,4)`, widened (SQL Server rounds to 4 places on write) |
| `varchar(n)`, `varchar(max)`, `char(n)` | `string` | `varchar`, `char` with size n (literals without `N`) |
| `nvarchar(n)`, `nvarchar(max)`, `nchar(n)` | `string` | `nvarchar`, `nchar` with size n |
| `text`, `ntext` | `string` | `varchar`, `nvarchar` (SQL Server allows `LIKE` but not `=` on these types) |
| `datetime`, `smalldatetime`, `date` | `DateTime` | `datetime`, `smalldatetime`, `date` |
| `datetime2(n)` | `DateTime` | `datetime2` with 7 digits; SQL Server rounds to n digits on write |
| `varbinary(n)`, `varbinary(max)`, `binary(n)`, `image` | `byte[]` | `varbinary`, `binary` with size n |
| any other name (`xml`, `sysname`, `bigint` on an `int`, …) | any | the .NET type's default parameter type |

PostgreSQL:

| Store type | .NET type | Parameter sent as |
|---|---|---|
| `jsonb`, `json` | `string` | `jsonb`, `json` (PostgreSQL has no `=` for `json`) |
| `varchar(n)`, `character varying(n)`, `char(n)`, `character(n)`, `bpchar` | `string` | `varchar`, `char` |
| `text` | `string` | `text` |
| `citext`, a native enum type, any other name | `string` (also an enum with `HasConversion<string>()`) | untyped: PostgreSQL reads the text as the column's type (`citext` comparisons stay case-insensitive). Lists use `= ANY (CAST(@p AS type[]))`. |
| `timestamp with time zone`, `timestamptz`, `timestamptz(n)` | `DateTime` | `timestamptz` |
| `timestamp`, `timestamp without time zone`, `timestamp(n)` | `DateTime` | `timestamp` |
| `date` | `DateTime` | `date` |
| `numeric(p,s)`, `decimal(p,s)`, `numeric` | `decimal` | `numeric` |
| `uuid` on `Guid`, any other name | any | the .NET type's default |

`ToQueryString()` declares each parameter with the type it is actually sent with.

### PostgreSQL `DateTime` rules

`DateTime` maps to `timestamp with time zone` by default, which stores an instant. The value's `Kind` decides what is sent; the same rule applies to parameters, list `Contains`, literals, inserts, updates, deletes, `ExecuteUpdateAsync` setters and `ToQueryString()`.

| Store type | `Kind=Utc` | `Kind=Local` | `Kind=Unspecified` | Read back as |
|---|---|---|---|---|
| `timestamp with time zone` (default) | sent as is | converted to UTC (same instant) | `InvalidOperationException` | `Kind=Utc` |
| `timestamp without time zone` (`HasColumnType`) | `InvalidOperationException` | sent as is (wall-clock time) | sent as is | `Kind=Unspecified` |
| `date` (`HasColumnType`) | date part sent | date part sent | date part sent | `Kind=Unspecified`, midnight |

The exceptions name the `Kind` and the store type and say what to do (`DateTime.SpecifyKind`, `ToUniversalTime()`/`ToLocalTime()`, or another store type); they don't contain the value. Values are stored as given, whatever the session `TimeZone`. A `DateTimeOffset` with a non-zero offset is sent as the same instant in UTC and read back with offset 0.

SQL Server has no `Kind` rules: `datetime2` stores the wall-clock value, `Kind` is ignored on write and is `Unspecified` on read.

EF Core's Npgsql provider behaves similarly but throws Npgsql's own exceptions for `Local` and `Unspecified` values; EF Micro converts `Local` to UTC.

## Constants and parameters

Captured variables are always parameters. Constants written in the query, built at run time (`Expression.Constant(userInput)`) or folded by the compiler (`new DateTime(2024, 1, 1)`) are also sent as parameters when their type can carry user data: `string`, `char`, `byte[]`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `Guid` and `decimal` (by the store-side type, so a value-converted type stored as one of these is covered too). They are named `@__0`, `@__1`, …; equal constants share one parameter. A list in the expression tree (`Expression.Constant(list)`, `list.AsQueryable()`) is a parameter like a captured list, so it can change between executions.

These stay literals: `null`, `bool`, integers, floating-point numbers, enums (numbers or names), the empty string, and constants EF Micro adds to a translation itself: the `0` in `COALESCE(SUM(x), 0)`, the `LIKE` escape character, enum names and `'True'`/`'False'` in the `CASE` of `ToString()`, the numbers of the round-half-to-even rule, `'epoch'` in `date_part` and `'00:00:00'` in `DATEDIFF_BIG`, the default of `GetValueOrDefault()`, and the `''` of null-safe concatenation. Values written in the query are parameters even when a translation uses them, such as the `'e'` in `Contains('e')`, `IndexOf('e')` or `Trim('e')`. A number literal next to a `tinyint` or `smallint` value in `COALESCE` or `CASE` (`n.Small ?? 7`, `GetValueOrDefault()`) is cast to that store type (`CAST(7 AS smallint)`), because SQL Server types such a result by its widest argument. A `float` literal is always written as `CAST(0.1 AS real)`: a plain `0.1` would be a wider number that no `real` column equals. A literal list in `Contains` (`new[] { "a", "b" }.Contains(x)`) is sent as one collection parameter, like a captured list.

Each distinct constant value is still its own query shape and plan, as before (QRY-10). Values that differ only in `DateTime.Kind`, `DateTimeOffset` offset or `decimal` scale are distinct constants. SQL text never contains user data: logs, traces (`db.query.text`) and `ToQueryString()` show parameters, whose values are masked unless sensitive data logging is on.

PostgreSQL literals that are still rendered (enum names, `LIKE` escape characters) are written as `E'...'` strings when they contain a backslash, so they are safe whatever `standard_conforming_strings` is.

## Known limits

Both providers:

- Casts of properties stored through a value converter are translated only for the built-in widening converters (small integer types, `char`) and for enums stored as a number (below). Properties with other converters (strongly typed ids, enums stored as text, custom converters) can be compared and used in `Contains`, but computing with a cast such as `(int)o.Status` is a translation error.
- Casts between enums and numbers mean what they mean in C#, for an enum stored as a number (the default, `HasConversion<long>()`, or a converter written as casts: `HasConversion(v => (short)v, v => (Status)v)`): `(int)o.Level == 257` is false for every value of a `byte` enum, `(double)o.Status / 2` has a fraction, `"#" + (int)o.Status` has the number and `((Status)o.Code).ToString()` the name. Comparisons read the column without a `CAST`, so an index on it is used. For an enum stored as text, `(int)o.Status` can be compared for equality with a number written in the query or captured, an `int?` too (it is compared as the enum value; a captured number outside the range of the enum's underlying type throws when the query runs); anything else is a translation error.
- Bitwise operators (`&`, `|`, `^`, `~`) on a value stored through a converter into a non-integer column (flags stored as text, `ulong` stored as `decimal`) are rejected.
- The elements of a group can only be used through aggregates (`g.Count()`, `g.Sum(...)`), not read with `g.First()`, `g.OrderBy(...)` or `g.ToList()`.
- `ExecuteUpdateAsync` on a query that projects several entities (`select new { c, o }`) is a translation error. Update the entity's own query, and read the other table in the setter value.
- A list in memory can be used with `Contains`, `Any(x => x == value)` and `All(x => x != value)`, but not joined or queried further.
- In the part of the query that becomes SQL, a member can be read from an object the query constructs only when its value is known. `Select(o => new Row(o.Id, o.Name)).Where(r => r.Name == …)` works when `Row` is a positional record (class or struct), and so do anonymous types, `KeyValuePair`, `Tuple` and `ValueTuple`, the parts of a constructed `DateTime`, `DateTimeOffset`, `DateOnly` or `TimeOnly`, and members set by an object initializer (`new Row { Name = o.Name }`, also after constructor arguments). The constructor of any other type can change its arguments, so reading a member it sets is a translation error, as is using such an object as a sort, grouping or join key or comparing it with `==`. The same goes for a record member that the record declares itself (`record Row(string Name) { public string Name { get; init; } = Name.Trim(); }`) or passes changed to its base record. The class can still be the result: `Select(o => new Row(o.Id, o.Name)).ToListAsync()`, also with paging and in nested collections. `Distinct` and set operations on it compare the constructor's arguments.
  - Whether a record redeclares a member as an auto-property with the same accessors, or changes it for its base record, is visible only in source code: EF Micro knows it for records in projects that reference it (its generator reports them). For a record compiled elsewhere the argument is used.
  - The members of `new TimeSpan(…)` (`Minutes`, `TotalMinutes`, …) are not its arguments and have no translation.
- Reading an unmapped property (`[NotMapped]`, `Ignore()`, computed) is client evaluation ([EFM1012](diagnostics.md#efm1012)). Where that is allowed, the entity is created from its columns only, so a property that nothing computes has its default value.

PostgreSQL:

- A `string` property mapped to a type Npgsql cannot read as text (`uuid`, `inet`, …) can be written and compared but not read: use the matching .NET type or a converter.
- A native enum column needs a string conversion (`HasConversion<string>()`); an integer-backed enum on a native enum column is not supported.
- Npgsql must know the `citext` and enum types before it reads them: create them before the data source first connects, or call `ReloadTypes()`.
- In a `TransactionScope`, a failed command aborts the whole transaction. Writes are protected by savepoints (`InsertRangeAsync` then costs two extra round trips); after a failed query, `ExecuteUpdate` or `ExecuteDelete` that aborted the transaction, EF Micro rolls the scope back, so completing it throws `TransactionAbortedException`.
- Savepoint names given to `CreateSavepointAsync` are passed to Npgsql, which quotes them only when their characters need it: use plain identifiers that are not SQL keywords (`check`, `order` fail).

SQL Server:

- On a `DbConnection` passed to `UseSqlServer`, a transaction begun outside EF Micro must be passed to `UseTransaction`: SqlClient rejects every command without it, and EF Micro then throws an `InvalidOperationException` that says so (PostgreSQL runs the commands in that transaction; only `InsertRangeAsync` needs `UseTransaction` there).
- In a `TransactionScope`, a failed statement usually doesn't abort the transaction, so single-row writes get no savepoint (one whose generated value a value converter cannot read throws, but stays in the scope). `InsertRangeAsync` sends `SAVE TRANSACTION` first (one extra round trip), so a failed range leaves none of its rows in the scope. SQL Server allows no savepoint in a distributed (promoted) transaction and cannot promote a transaction that has one, so when the application enables `TransactionManager.ImplicitDistributedTransactions` (Windows) or the transaction is already distributed, no savepoint is made and a failed range rolls the scope back. Errors that roll back the whole transaction (a failed conversion, any error under `XACT_ABORT ON`) make EF Micro roll the scope back, so later operations in it fail instead of running without a transaction, and completing it throws `TransactionAbortedException`.
- No interval type: date/time arithmetic with `TimeSpan` values is not translated.
- `TimeSpan` stored as `time` holds 0 to 24 hours only.
- `x.Double.ToString()` and a `double` or `float` joined to text have at most 6 significant digits (`CAST(x AS nvarchar(max))`): `1234567.5` becomes `1.23457e+006`. Read the number and format it in C#, or cast it to `decimal` first.
- Values compared with or written to a `varchar`/`char` column are sent as `varchar`, so that its index can be used. Characters outside the column's code page become `?`, as they do when stored, so `x.Ansi == "漢"` matches a stored `?`. Use `nvarchar` for such text.
- No subqueries in aggregates over group rows (Msg 130). A subquery in a `GroupBy` key is computed in a derived table first, as in EF Core.
- `TrimStart(char)`/`TrimEnd(char)` (one or several characters) are not translated; `Trim(char)` and `Trim('a', 'b')` need SQL Server 2017.
- Lists of more than 1,024 values, and shorter ones that would bring the command to more than 2,000 parameters, use `OPENJSON`, which needs database compatibility level 130 or higher. Their JSON values use ISO 8601 formats and keep every digit.
- Concurrency and row counts: `UpdateAsync`, `DeleteAsync`, inserts without read-back and `ExecuteUpdateAsync`/`ExecuteDeleteAsync` append `SELECT @@ROWCOUNT;`, so `SET NOCOUNT ON` and triggers do not change the counts EF Micro checks or returns.
- Tables with triggers (`HasTrigger`): generated values are read after the triggers ran, with a second statement in the same command. Outside a transaction, such an insert or update runs in one of its own (two extra round trips).
- `INSTEAD OF INSERT` triggers: SQL Server counts a row the trigger skipped as inserted. With `HasTrigger` and a value to read back (an identity key, a computed column), EF Micro notices that the row is not there and throws `MicroUpdateException`. An insert that reads nothing back, such as one with an assigned key and no generated columns, succeeds although the row was skipped. An identity key that the trigger's own `INSERT` generated cannot be read back, so inserting through such a trigger always throws, and the row is not stored.
- Client-generated `Guid` keys sort in insertion order in SQL Server (MAP-10): SQL Server orders `uniqueidentifier` by its last bytes first, so EF Micro writes an increasing counter there (as EF Core's SQL Server provider does) instead of generating version 7 Guids, and new keys go to the end of a clustered index. `UseSqlServer(…, o => o.UseVersion7GuidKeys())` generates version 7 Guids instead (they land at random places in a clustered index). Alternatively, let the database generate the key: `NEWSEQUENTIALID()` as the column default and `ValueGeneratedOnAddOrUpdate()` on the key. `ValueGeneratedOnAdd()` or `[DatabaseGenerated(Identity)]` on a `Guid` key still means a client-generated value, as in EF Core.
- The SQL Server integration tests run in CI against SQL Server 2022 (x64), and locally against an existing server named by `EFMICRO_SQLSERVER_CONNECTION` (for example SQL Server in Docker on another machine, from an arm64 one).
