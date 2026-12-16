# Fix notes: writes (W-3, W-5, W-7 … W-13, A-3)

Doc changes the docs agent must make, the behavior decisions taken, and differences from EF Core for PRD §11.

## W-3 SQL Server row counts come from the statement

- **Behavior:** on SQL Server, `UpdateAsync`/`DeleteAsync` without read-back now always end with `SELECT @@ROWCOUNT;`
  (before: only with `HasTrigger`). With read-back the `OUTPUT` rows are counted, as before. The ADO.NET rows-affected
  value is never trusted on SQL Server: it adds rows written by triggers (hiding a 0-row conflict) and is -1 under
  `SET NOCOUNT ON` (reported as success before). A negative row count from any driver now throws
  `MicroUpdateException` ("did not report the number of affected rows") instead of counting as success; the version
  counter is not incremented.
- `ExecuteUpdateAsync`/`ExecuteDeleteAsync` on SQL Server also end with `SELECT @@ROWCOUNT;` and return that value
  (new SPI member `QuerySqlGenerator.WriteCommandsSelectRowCount`, true on SQL Server), so they return the statement's
  own count under `SET NOCOUNT ON` and on tables with triggers. EF Core returns the ADO.NET value (-1 under NOCOUNT,
  trigger rows included): difference for PRD §11 / migration guide ("ExecuteUpdate/ExecuteDelete return the rows the
  statement changed, never trigger rows or -1").
- **Docs:** ARCHITECTURE §7 "Writes" bullet on SQL Server `HasTrigger`: say that updates without read-back and deletes
  *always* append `SELECT @@ROWCOUNT;` (not only with `HasTrigger`), and why (trigger rows, NOCOUNT). The
  `SqlServerUpdateSqlGenerator` description in §7 "SQL Server" bullet likewise. Mention
  `QuerySqlGenerator.WriteCommandsSelectRowCount` in the SPI additions list. PRD WRT-7 is unchanged (HasTrigger still
  selects the table-variable read-back).
- **CI only:** `SqlServerRowCountIntegrationTests` (NOCOUNT connection: stale update/delete throw, set-based counts;
  AFTER UPDATE/DELETE trigger without `HasTrigger` that writes a log row: stale update/delete throw, set-based writes
  return only their own rows).
