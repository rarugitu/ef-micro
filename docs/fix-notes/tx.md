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
  25P02) instead of returning normally after PostgreSQL answered `COMMIT` with `ROLLBACK`. The check runs only when
  the transaction may be aborted (see "W-2 follow-up" below), so most commits cost no extra round trip. This catches every cause: a failed EF Micro query, `ExecuteUpdateAsync`/`ExecuteDeleteAsync`,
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
  round trip, only when a command in it failed or other code could use it, see the W-2 follow-up) and throws instead of reporting PostgreSQL's silent rollback as success. A failed commit ends the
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

## W-1: InsertRangeAsync in a TransactionScope when the connection is not enlisted

**Behavior now**

- `InsertRangeAsync` skips its own transaction inside an ambient `TransactionScope` only when its connection is really
  enlisted in it: a connection EF Micro opened inside the scope whose connection string does not say `Enlist=false`, or
  an already-open user `DbConnection` (EF Micro enlists it explicitly, TX-5). Otherwise (`Enlist=false` connection
  string, data source or user connection) it starts a local transaction, as outside a scope, so the range is atomic.
- Such a non-enlisted range commits on its own: `Enlist=false` keeps the connection out of the scope, so completing or
  not completing the scope does not affect it (the same as every other write on that connection).
- New provider SPI member `DatabaseProvider.EnlistsInAmbientTransaction(DbConnection)`: reads `Enlist` from the
  connection string (Npgsql and SqlClient builders; the base class parses the keyword generically, default true).

**Docs to change**

- `docs/ARCHITECTURE.md:135` (TX-1 bullet): "nothing extra inside an ambient `TransactionScope`" → "nothing extra when
  the connection is enlisted in an ambient `TransactionScope`; a connection with `Enlist=false` gets an implicit
  transaction".
- PRD TX-5: may add "`InsertRangeAsync` stays atomic when the connection does not enlist (`Enlist=false`)". No PRD §11
  entry (EF Core's `SaveChanges` behaves the same: it starts its own transaction when the connection is not enlisted).

## W-6: overlapping operations in a TransactionScope

**Behavior now**

- While an ambient `System.Transactions` transaction is active, operations on one context instance must not overlap
  within that transaction: the second one throws the TX-3 `InvalidOperationException` ("A second operation was started
  on this context instance while a transaction is active (an ambient TransactionScope) ... (TX-3)") instead of opening
  a second connection (which did not see the first one's uncommitted rows, could block on its locks until the command
  timeout, or made the transaction distributed: `55000 prepared transactions are disabled` / `TransactionAbortedException`).
- The guard is per ambient transaction: flows with a different ambient transaction (`RequiresNew`) or none
  (`Suppress`, or outside any scope) may still overlap on the same context (CTX-4). A user-supplied `DbConnection` was
  already guarded; inside a scope its error now uses the TX-3 transaction wording.
- An enumerator that is abandoned without being disposed keeps the guard, as it already did for explicit transactions.

**Docs to change**

- `docs/ARCHITECTURE.md` §5 Connections, second bullet: "With a `MicroTransaction`, `UseTransaction` or an ambient
  `TransactionScope` active, operations must not overlap: a second concurrent operation throws ... (TX-3). In a scope each
  operation still opens its own (enlisted) connection; the guard is per ambient transaction."
- PRD TX-3: "While a transaction is active (explicit, external or ambient), concurrent operations on the same context
  instance throw a clear error." PRD §11 row "Context is not thread-safe | Concurrent operations are safe outside a
  transaction": add "(an explicit, external or ambient `TransactionScope` transaction)".

## W-4: disposing a context or transaction while an operation runs in the transaction

**Decision:** throw, and end the transaction when the operation ends. "Wait for the in-flight operation, then roll
back" cannot be made robust: an enumerator that is never disposed holds the operation open forever, and disposing from
inside one's own `await foreach` would wait for itself. So:

- `MicroContext.Dispose`/`DisposeAsync` and `MicroTransaction.Dispose`/`DisposeAsync`, while an operation holds the
  context's TX-3 guard (a command running in the transaction, possibly on another thread, or a query in it still being
  enumerated), never touch the busy connection and never wait: they throw `InvalidOperationException` ("the transaction
  was disposed ... while an operation was still running in it ... It is rolled back, and its connection released, when
  that operation ends or the query's enumerator is disposed ... (TX-3)"). The transaction is detached at once
  (`CurrentTransaction` is null, a disposed context rejects new operations), and the operation's lease rolls it back and
  releases the connection when it ends. So no hang, and no session left `idle in transaction` once the operation ends.
- An enumerator that is never disposed keeps its transaction open until it is (the dispose call has thrown to say so).
- `CommitAsync`, `RollbackAsync`, `CreateSavepointAsync`, `RollbackToSavepointAsync`, `ReleaseSavepointAsync` and
  `BeginTransactionAsync` take the same guard, so overlapping an operation throws the TX-3 error instead of using the
  connection concurrently.
- `RollbackAsync` now ends the transaction even when the rollback itself fails (broken connection), like `CommitAsync`.

**Docs to change**

- `docs/ARCHITECTURE.md` §5 Connections: add "Disposing a context or transaction while an operation runs in the
  transaction throws `InvalidOperationException`; the transaction is rolled back when the operation ends. Commit,
  rollback and savepoint calls are operations for TX-3."
- PRD TX-2: "Disposing without a commit rolls back" → add "(disposing while an operation still runs in the transaction
  throws, and the rollback happens when that operation ends)". TX-3: "commit, rollback and savepoints count as
  operations".
- PRD §11: EF Core does not guard this (it disposes the connection under the running command); EF Micro throws from
  `Dispose` here. Worth a row: "Disposing a context while an operation runs in its transaction | Throws
  `InvalidOperationException`; the transaction is rolled back when the operation ends".

## A-1: non-generic `MicroContextOptions` registered for another context

**Behavior now** (EF Core's): the `MicroContext(MicroContextOptions)` constructor throws `InvalidOperationException`
when `options.ContextType` is not assignable from the context's type, i.e. options built as
`MicroContextOptions<OtherContext>`. The message names both types and says to give each context a constructor taking
`MicroContextOptions<TContext>`. Non-generic options built by hand (`ContextType` is `MicroContext`) and options of a base
context type are still accepted. The DI registration itself is unchanged (`TryAdd` of the non-generic
`MicroContextOptions` still resolves to the first registered context's options); a second context with a non-generic
constructor parameter now fails at construction instead of silently running with the first context's provider.

**Docs to change**

- `docs/PRD.md` CTX-2: add "With several contexts, each context's constructor takes `MicroContextOptions<TContext>`;
  options built for another context type are rejected." README's DI section (if it shows a non-generic constructor)
  should use the generic one. No PRD §11 entry (same as EF Core).
- XML doc of the constructor updated in code.

## W-13 (transaction items)

**Fixed**

- `UseTransaction(external)` now sets `CurrentTransaction` to a `MicroTransaction` wrapping the external
  `DbTransaction` (as EF Core's `UseTransaction` returns and exposes a non-owned transaction). `CommitAsync` /
  `RollbackAsync` / savepoints on the wrapper act on the external transaction (commit includes the PostgreSQL W-2 check;
  a failed commit rolls the external transaction back and ends the wrapper); disposing the wrapper, or the context, only
  stops the context from using it (no rollback, no dispose: the caller owns it). `UseTransaction(null)` clears
  `CurrentTransaction`; passing another transaction replaces it. `BeginTransactionAsync` still throws while an external
  transaction is in use.
- After a failed `CommitAsync` the context is no longer stuck (done in the W-2 commit, rollback in W-4): the transaction
  is rolled back and ends, `CurrentTransaction` is null, a new transaction can begin, `RollbackAsync()`/dispose on the
  failed one do nothing. Covered by a PostgreSQL test with a deferred unique constraint that fails at `COMMIT`.
- A user `DbConnection` with a caller transaction that was not passed to `UseTransaction`: `InsertRangeAsync` now
  throws `InvalidOperationException` "InsertRangeAsync could not start its transaction on the DbConnection this context
  was configured with: the connection most likely has a transaction that EF Micro does not know about. Pass it to
  UseTransaction(transaction) ... (TX-4)" (inner: the provider's error) instead of the raw Npgsql/SqlClient
  `InvalidOperationException`. Not changed: on SQL Server, single-row writes and queries on such a connection still get
  SqlClient's own "requires the command to have a transaction" error (Npgsql runs them in the caller's transaction).

**Documented only (PRD §11; no small correct fix without change tracking)**

- Version counters after a rollback: `UpdateAsync` increments a version-counter property on the entity after a
  successful UPDATE. When the caller then rolls the transaction back, the database keeps the old version but the entity
  holds the incremented one, so the next `UpdateAsync` of that instance throws `MicroConcurrencyException`. Reload the
  entity (or reset the counter) after a rollback. EF Core behaves the same for tracked entities (it does not revert
  property values on rollback). Suggested §11 row: "Rolling back a transaction does not undo in-memory changes EF Micro
  made to entities (generated keys and values read back, incremented version counters): reload them."
- Split queries (`AsSplitQuery`) run their statements one after the other on one connection; outside a transaction each
  statement sees the data committed at its own start, so a concurrent write between them can give inconsistent results
  (a parent without some of its children). Same as EF Core. To get one consistent view, run the query in
  `BeginTransactionAsync(IsolationLevel.RepeatableRead)` (PostgreSQL) or `IsolationLevel.Snapshot` (SQL Server, with
  snapshot isolation enabled). Suggested §11/QRY text: "Split queries are not transactional on their own."

**Docs to change**

- `docs/PRD.md` TX-4 and README/PRD transaction samples: `UseTransaction` exposes the transaction as
  `CurrentTransaction`; the caller still owns it.
- `docs/ARCHITECTURE.md` §5 Connections: "`UseTransaction` wraps the external transaction in a non-owning
  `MicroTransaction` (`CurrentTransaction`)".

## D-2: `BeginTransactionAsync(CancellationToken)` (code part)

**Behavior now** (EF Core's shape): two overloads,
`BeginTransactionAsync(CancellationToken cancellationToken = default)` and
`BeginTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken = default)`. The PRD sample
`await db.BeginTransactionAsync(ct)` now compiles. Source compatible for existing calls (`()`, `(level)`,
`(level, ct)`, `(cancellationToken: ct)`); the old method keeps its binary signature (only its `isolationLevel`
default was removed). XML crefs updated.

**Docs to change (docs agent)**

- `docs/ARCHITECTURE.md:66` (API listing): replace the single signature with the two overloads above.
- `docs/PRD.md:305` TX-2: "`BeginTransactionAsync(isolationLevel?)`" → "`BeginTransactionAsync([isolationLevel], [cancellationToken])`"
  or list both overloads. `docs/PRD.md:219` sample is now correct as is.

## W-2 follow-up: probe a PostgreSQL transaction before commit only when it may be aborted

**Behavior now.** `CommitAsync` runs the `SELECT 1` check only when the transaction may be aborted. A transaction is marked
"may be aborted" (sticky, never cleared) when:

- an EF Micro operation in it does not end cleanly: every operation's connection lease must be completed explicitly
  after its last command (queries after their reader is closed, writes after the savepoint is released), so any error
  (database error, timeout, cancellation, a failed reader close, even a client-side shaping error) leaves it marked. A
  streaming query that the caller stops early counts as clean if every row read so far, and the reader's close,
  succeeded. A failed single-row write or range undone by its savepoint (rollback to savepoint succeeded) is clean.
- `MicroTransaction.DbTransaction` is read (the caller can then run its own commands in the transaction);
- a user savepoint call (`CreateSavepointAsync`, `RollbackToSavepointAsync`, `ReleaseSavepointAsync`) fails;
- it was started on a user-supplied `DbConnection`, or the options have command interceptors (they get every
  `DbCommand`, so its connection), or it wraps a transaction passed to `UseTransaction`.

So a transaction with only EF Micro's own successful commands (and failed writes its savepoints undid) commits in one
round trip. The provider SPI changed to `CommitTransactionAsync(DbTransaction transaction, bool mayBeAborted,
CancellationToken)`; the default ignores `mayBeAborted`, so SQL Server is unchanged.

Tests (`TxFixCommitProbeTests`, PostgreSQL only) read Npgsql's command log: no `SELECT 1` on the happy path (inserts,
range insert, update, queries incl. an early-stopped stream, sync query, `ExecuteDeleteAsync`) or after failed writes
undone by savepoints; the probe runs and the commit throws after a raw `SELECT 1/0` via `DbTransaction`, a failed async,
sync or early-stopped streaming query, a failed `ExecuteUpdateAsync`, a failed `RollbackToSavepointAsync`; it runs with
a user-supplied connection and with interceptors.

**Docs to change.** Wherever the W-2 entries above say a PostgreSQL commit costs one more round trip (ARCHITECTURE §5,
PRD TX-2), say instead: "only when a command in the transaction failed (and no savepoint undid it), or other code could
use the transaction (its `DbTransaction` was read, a user-supplied connection, `UseTransaction`, command interceptors)".
The `MicroTransaction.DbTransaction` XML doc now says reading it makes the PostgreSQL commit check first.

## W-6 follow-up: the per-scope guard only for connections that enlist

**Behavior now.** Inside a `TransactionScope`, the per-scope TX-3 guard is taken only when the operation's new connection
enlists in the scope (`DatabaseProvider.EnlistsInAmbientTransaction`, i.e. not `Enlist=false`). A connection that does
not enlist runs outside the scope, so overlapping operations on such connections work as without a scope (e.g. updating
rows while streaming them), instead of the TX-3 error W-6 introduced. A user-supplied connection keeps its
one-connection guard; its error says "transaction" only when the connection is (or will be) enlisted.

**Docs to change.** Where the W-6 entry says overlapping operations in one scope throw TX-3, add "on connections that
enlist in the scope (not with `Enlist=false`)".

## W-2 follow-up: the shared `AtomicWrite.None` keeps no state

`AtomicWrite.None` is one instance shared by every write on every thread. `Fail` stored the first failure in it (an
exception with inner `DbException` and key values, kept for the process lifetime) and `CommitAsync` set a flag, both
from many threads. Now `Fail`, `CommitAsync` and `DisposeAsync` do nothing for kind `None`. Internal only; no doc change.

## W-2 follow-up: savepoints for writes in a TransactionScope (PostgreSQL)

**What was wrong.** On a connection enlisted in a `TransactionScope`, writes got no savepoint. On PostgreSQL a failed
write (e.g. a duplicate key the caller catches) aborts the scope's transaction, and completing the scope then stored
nothing, silently (Npgsql commits the enlisted transaction, PostgreSQL answers `ROLLBACK`).

**Behavior now.** Where the provider sends savepoint statements (`SupportsSavepointStatements`, PostgreSQL), writes on an
enlisted connection are protected like in a `BeginTransactionAsync` transaction: single-row writes with
`SAVEPOINT`/`RELEASE SAVEPOINT` in their own command (no extra round trip on success), `InsertRangeAsync` with separate
`SAVEPOINT` and `RELEASE SAVEPOINT` commands (two round trips, as `SaveAsync`/`ReleaseAsync` in a user transaction). A
failed write undoes only itself and the scope can still complete. Npgsql runs an enlisted connection's commands in a real
local transaction, so savepoints work there. The `SupportsSavepointStatements` XML doc now says it also applies to
enlisted connections.

**SQL Server: unchanged (reasoned, not tested locally).** An enlisted `SqlConnection` has no `DbTransaction`, so
`SqlTransaction.Save` is not available; a raw `SAVE TRANSACTION` is not safe in general (error 627 in a distributed,
promoted transaction). A failed statement does not abort a SQL Server transaction (unless `XACT_ABORT` is on), so
single-row writes are fine. Remaining SQL Server gap: an `InsertRangeAsync` of more than one batch (default 42 rows) that
fails in a later batch leaves the earlier batches' rows in the scope's transaction; if the caller catches the exception
and completes the scope, they are committed. (Also with `XACT_ABORT ON` any failed statement dooms the transaction, which
SqlClient reports loudly.)

**Docs to change.** ARCHITECTURE §5 / PRD TX-5: "In a `TransactionScope`, a failed write undoes only itself on PostgreSQL
(savepoint) and on SQL Server (statement atomicity); exception: on SQL Server a failed multi-batch `InsertRangeAsync`
keeps its earlier batches in the scope's transaction, so do not complete a scope after a failed range."

## W-2 follow-up: an executed hook that throws after `InsertAsync` does not undo it

**What was inconsistent.** In a transaction, when an interceptor's `CommandExecuted(Async)` hook threw after `InsertAsync`,
SQL Server rolled the row back (its savepoint was still open), while PostgreSQL kept it (the savepoint is released by the
insert command itself). `UpdateAsync`/`DeleteAsync` already completed their savepoint before the hook (row kept on both),
and outside a transaction the row is committed before the hook anyway.

**Behavior now.** `InsertAsync` completes its savepoint before the executed hooks run, so on every provider an exception
from an executed hook propagates but the write stays (in the caller's transaction, which they can roll back).
`InsertRangeAsync` is unchanged: its hooks run per batch inside the range's atomic write, so a throwing hook undoes the
whole range on every provider. (The transaction is marked "may be aborted", so a PostgreSQL commit then checks it.)

**Docs to change.** `IMicroCommandInterceptor` remarks (DIA-4) could add: "An exception from an executed hook does not
undo a single-row write (`InsertAsync`, `UpdateAsync`, `DeleteAsync`); for `InsertRangeAsync` it undoes the whole range."

## W-2 follow-up: a failed query in a TransactionScope (PostgreSQL) makes completing the scope throw

**What was wrong (found while fixing the scope write case).** Savepoints protect EF Micro's writes, but a failed query,
`ExecuteUpdateAsync` or `ExecuteDeleteAsync` (or a timeout / cancellation mid-command) on a connection enlisted in a
`TransactionScope` still aborts the PostgreSQL transaction, and completing the scope then committed nothing without an
error. EF Micro does not run the scope's commit, so the `BeginTransactionAsync` check (SELECT 1 before COMMIT) cannot be
used there.

**Behavior now.** When an operation on an enlisted connection does not end cleanly (the same lease tracking as the
commit check), EF Micro asks the provider whether the transaction was aborted (`DatabaseProvider.IsTransactionAborted`/
`IsTransactionAbortedAsync`, new virtual SPI members; PostgreSQL runs `SELECT 1` and looks for 25P02, the default says
no). If it was, EF Micro rolls back the ambient transaction (`Transaction.Rollback(exception)`), so later operations in
the scope fail and disposing the completed scope throws `TransactionAbortedException` (inner `InvalidOperationException`
"EF Micro: a command in this TransactionScope failed, and the database then aborted the whole transaction ..."). Cost: one
round trip, only after a failed operation in a scope. A failure that did not abort the transaction (e.g. `Single` over two
rows) leaves the scope alone. SQL Server is unchanged (the default returns false).

**Docs to change.** PRD TX-5 / ARCHITECTURE §5: "On PostgreSQL a failed query, `ExecuteUpdate` or `ExecuteDelete` in a
`TransactionScope` aborts its transaction; EF Micro then rolls the scope back, so completing it throws
`TransactionAbortedException` instead of committing nothing silently." The SPI list in the provider docs gains
`IsTransactionAborted(Async)`.
