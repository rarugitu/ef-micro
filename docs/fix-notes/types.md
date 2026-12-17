# Fix notes: types (S-6, S-5, S-3, Q-13, D-23)

Notes for the docs agent. Each section: the behavior now, the doc changes needed, and differences from EF Core.

## S-6 TimeSpan literals (PostgreSQL interval, SQL Server time)

Behavior now:
- PostgreSQL `interval` literals are rendered as `INTERVAL '1 days 06:00:00'`, `INTERVAL '-1 days -06:00:00'`,
  `INTERVAL '-01:02:03'`, `INTERVAL '00:00:01.5'`: a days field when the span has whole days, then the time with the
  span's sign on each field, microseconds at most (ticks below a microsecond are truncated, as Npgsql does for
  parameters). This is the value Npgsql sends for the same `TimeSpan` parameter (days + time, no months). Before, the
  .NET `"c"` format `1.06:00:00` was read by PostgreSQL as 1.06 seconds, and negative day spans failed with 22007.
- SQL Server `time` holds 00:00:00 to 23:59:59.9999999. A `TimeSpan` of 24 hours or more, or a negative one, now throws
  `InvalidOperationException` ("EF Micro: a TimeSpan of 24 hours or more cannot be sent to SQL Server's 'time' type
  ...") both as a literal and as a parameter (query parameters and writes), instead of a literal SQL Server rejects or a
  raw SqlClient overflow. The message does not contain the value. In-range literals are `'06:00:00'`,
  `'00:00:01.5'` (no trailing zeros).

Docs:
- PRD MAP-9 (type table): `TimeSpan` → SQL Server `time` holds only 00:00:00–23:59:59.9999999 (longer or negative spans
  throw; use a converter to ticks/bigint); PostgreSQL `interval` holds any span (months are never produced).
- PRD §11 (differences from EF Core): EF Core sends an out-of-range `TimeSpan` to SqlClient, which throws an
  `OverflowException`; EF Micro throws its own `InvalidOperationException` before sending.

## D-23 PostgreSQL DateTime Kind rules (done before S-5: S-5 moves DateTime constants from literals to parameters, which needed the same check)

Behavior now: one rule per store type, applied on every path that sends a value (scalar parameters, list `Contains`
arrays, literals, entity inserts/updates/deletes, `ExecuteUpdateAsync` setters, `ToQueryString` declarations). It lives
in a new `protected virtual object TypeMapping.NormalizeProviderValue(object)` hook that `TypeMapping.ToProviderValue`
applies after the value converter; every sending path already goes through `ToProviderValue`.

| PostgreSQL store type | `DateTime` Kind=Utc | Kind=Local | Kind=Unspecified | read back as |
|---|---|---|---|---|
| `timestamp with time zone` (default for `DateTime`) | sent as is | converted to UTC (same instant) | `InvalidOperationException` "EF Micro: a DateTime with Kind=Unspecified cannot be sent to PostgreSQL's 'timestamp with time zone' type ..." | Kind=Utc |
| `timestamp with time zone` for `DateTimeOffset` | offset 0 as is; any other offset converted to the same instant in UTC | | | offset 0 |

(The rows for `timestamp without time zone` and `date` mapped to `DateTime` are added under S-3.)

- Before: the scalar-parameter path, list `Contains` (array parameter) and writes failed with Npgsql's raw
  `InvalidCastException` ("Cannot write DateTime with Kind=Unspecified ..."); Local values in a list `Contains` failed
  too (only scalar Local values were converted). Now all paths behave the same.
- The exception message no longer contains the value (sensitive-data rule); it names the Kind and the store type and
  says what to do (`DateTime.SpecifyKind(value, DateTimeKind.Utc)`, `ToUniversalTime()`, or map the column to
  `timestamp without time zone`).
- `ToQueryString()` on PostgreSQL now declares the value actually sent: a `DateTimeOffset` with offset +02:00 is
  declared as its UTC instant (`'2024-01-01T00:00:00+00:00'`), a Local `DateTime` as UTC; an Unspecified one throws.
  One existing test expectation changed accordingly (`PostgreSqlQuerySqlTests.DateTimeOffset_parameter`).
- SQL Server: no Kind rules (`datetime2` stores the wall-clock value; Kind is ignored on write, Unspecified on read).

Docs:
- New section (PRD MAP-9 notes or a "PostgreSQL date and time" section in the provider docs): the table above, plus
  "PostgreSQL `DateTime` is UTC-only `timestamptz` by default" (also D-22 for PRD §11).
- PRD §11: EF Core's Npgsql provider throws Npgsql's `InvalidCastException`/`ArgumentException` for Unspecified (and
  for Local) values; EF Micro converts Local to UTC and throws its own `InvalidOperationException` for Unspecified.

## S-3 (part 1) SQL Server decimal defaults: parameters and casts

Behavior now:
- A `decimal` property without configured precision keeps the EF Core column default `decimal(18,2)` on SQL Server
  (`numeric` on PostgreSQL). No model-build warning was added.
- SQL Server decimal parameters are sent with the mapping's precision/scale widened to the value's own digits
  (trailing zeros ignored): `1.5` → `decimal(18,2)`, `0.12345` → `decimal(18,5)`, a `decimal(19,4)` column with
  `0.123456` → `decimal(19,6)`. Before, SqlClient truncated the value to the mapping's scale (1.23456 → 1.23), so
  `Price == 1.234m` matched a 1.23 row, `o.Qty * 0.12345m` computed with 0.12, and `ToQueryString` declared
  `decimal(19,4)` while sending (18,2). Values within the column's facets keep the column type (plan reuse).
- Writes: a value with more digits than the column is now rounded by SQL Server to the column's scale
  (1.235 → 1.24, the same as PostgreSQL), not truncated by SqlClient (1.23).
- `ToQueryString` on SQL Server declares the facets actually sent (`DECLARE @__rate_0 decimal(18,5) = 0.12345;`).
- `(decimal)x` on SQL Server: integers are cast to `decimal(3|5|10|19|20, 0)` by operand type (exact); `float`/`double`
  to `decimal(38,18)` (values of 10^20 or more raise an overflow error). Before: `decimal(18,2)`, which rounded to 2
  places. PostgreSQL casts to unconstrained `numeric` (unchanged; PostgreSQL keeps 15 significant digits of a double,
  like C#). On SQL Server a double converted with `decimal(38,18)` keeps its exact binary digits (0.1 → 0.100000000000000006),
  where C# keeps 15 significant digits (0.1).

Docs:
- PRD MAP-9: "`decimal` defaults to `decimal(18,2)` on SQL Server and `numeric` on PostgreSQL; configure precision with
  `[Precision]`/`HasPrecision`/`HasColumnType`. Parameters never lose digits: SQL Server parameters are widened to the
  value's scale; values with more digits than the column are rounded by the database when written."
- PRD §11 (differences from EF Core): EF Core sends decimal parameters with the column's facets, so SqlClient truncates
  extra digits in comparisons, arithmetic and writes; EF Micro widens them (comparisons follow C#, writes round).
  EF Core casts `(decimal)x` to `decimal(18,2)`; EF Micro uses an exact decimal for integers and `decimal(38,18)` for
  floating-point values on SQL Server.
