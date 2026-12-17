# Fix notes: tx area (transactions and connections)

Notes for the docs agent: for each task, the doc change needed, the behavior decision, and differences from EF Core
for PRD §11.

## W-2: failed single-row write in a transaction; CommitAsync after PostgreSQL aborted the transaction

**Behavior now**

- `InsertAsync`, `UpdateAsync` and `DeleteAsync` inside a transaction (`BeginTransactionAsync` or `UseTransaction`) are
  protected by the savepoint `__EFMicroSavepoint`, like `InsertRangeAsync` already was. A failed write undoes only
  itself and the transaction stays usable, also on PostgreSQL (where a failed statement otherwise aborts the whole
  transaction with 25P02).
- PostgreSQL: the savepoint statements travel in the write's own command
  (`SAVEPOINT "__EFMicroSavepoint"; <write>; RELEASE SAVEPOINT "__EFMicroSavepoint";`), so a successful write costs no
  extra round trip. Only a failure costs one (`ROLLBACK TO SAVEPOINT ...; RELEASE SAVEPOINT ...;`). The rollback is
  sent only when the failed command reached the database (the error carries a SQLSTATE, or it is a command timeout); a
  write that failed before it was sent (interceptor, parameter value, cancellation before start) leaves nothing to undo.
  The logged SQL and the `CommandText` seen by `IMicroCommandInterceptor` include these savepoint lines.
- SQL Server: as the range path does, `SqlTransaction.Save` (one extra round trip, `SAVE TRANSACTION`) before the
  write; `Rollback(name)` on failure. SQL Server has no savepoint release.
- New provider SPI members on `DatabaseProvider` (experimental): `SupportsSavepointStatements` (PostgreSQL: true),
  `CreateSavepointSql`/`ReleaseSavepointSql`/`RollbackToSavepointSql`, and `CommitTransactionAsync`.
- `MicroTransaction.CommitAsync` on PostgreSQL first runs `SELECT 1` in the transaction: in an aborted transaction it
  fails with 25P02, and the commit then throws `InvalidOperationException` ("the transaction cannot be committed
  because a command in it failed ... It has been rolled back and nothing in it was saved", inner `PostgresException`
  25P02) instead of returning normally after PostgreSQL answered `COMMIT` with `ROLLBACK`. Cost: one extra round trip
  per commit on PostgreSQL. This catches every cause: a failed EF Micro query, `ExecuteUpdateAsync`/`ExecuteDeleteAsync`,
  a canceled or timed-out command, and raw ADO.NET/Dapper commands on the shared connection.
- When `CommitAsync` fails for any reason, the transaction is rolled back and ends: `CurrentTransaction` becomes null,
  the context can start a new transaction, a later `RollbackAsync()` or dispose does nothing, a second `CommitAsync()`
  throws "the transaction failed to commit and was rolled back". (This is also the W-13 item "after a failed
  CommitAsync the context is stuck until the transaction is disposed".)
- A failed `InsertRangeAsync` in a transaction now also releases `__EFMicroSavepoint` after rolling back to it, so it
  is no longer left defined.

**Docs to change**

- `docs/ARCHITECTURE.md:135` (§5 Connections, the TX-1 bullet): now true as written ("a savepoint inside the user's
  transaction (so a failure undoes only that write and the transaction stays usable, also on PostgreSQL)"), but extend
  it from `InsertRangeAsync` to every entity write: "Every entity write inside the user's transaction gets a savepoint
  (`__EFMicroSavepoint`); on PostgreSQL its `SAVEPOINT`/`RELEASE SAVEPOINT` are sent in the write's own command, on SQL
  Server `SqlTransaction.Save` adds a round trip. Set-based writes (`ExecuteUpdateAsync`/`ExecuteDeleteAsync`) and
  queries get no savepoint." Add: "On PostgreSQL `CommitAsync` checks that the transaction is not aborted (one `SELECT 1`
  round trip) and throws instead of reporting PostgreSQL's silent rollback as success. A failed commit ends the
  transaction."
- PRD TX-1/TX-2 (§8.6): TX-2 can add "Committing a transaction the database already rolled back (PostgreSQL after a
  failed command) throws." D-8 (WRT-2, ARCHITECTURE:135) is resolved by this and W-1.
- PRD §11 (differences from EF Core): D-22 lists "no savepoint per write (W-2)": replace it with: "Every entity write in
  a transaction gets its own savepoint (EF Core uses one per `SaveChanges`); set-based writes and queries do not. On
  PostgreSQL `CommitAsync` throws when an earlier command failed and PostgreSQL aborted the transaction (EF Core
  returns normally and nothing is saved)."
- XML docs updated in code: `MicroTransaction.CommitAsync`/`RollbackAsync`, `DatabaseProvider` members.

**Not done (decision)**

- Set-based writes and queries in a transaction are not wrapped in savepoints (EF Core does not do it either); a
  failure there aborts a PostgreSQL transaction, and `CommitAsync` then throws (above).
- Ambient `TransactionScope`: no savepoints (there is no `DbTransaction`); a failure aborts the scope's PostgreSQL
  transaction and Npgsql throws `TransactionAbortedException` when the completed scope is disposed (checked with
  Npgsql 11), so nothing is lost silently.
