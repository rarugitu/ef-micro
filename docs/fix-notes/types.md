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
