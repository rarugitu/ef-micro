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

## W-5 Derived tables in ExecuteUpdate/ExecuteDelete

- **Fix:** `QuerySqlGenerator.Generate` renders write commands with the source tables at "top-level FROM" depth, so a
  derived table joined into `UPDATE … FROM` / `DELETE … USING` (PostgreSQL) or `INNER JOIN` (SQL Server) is
  parenthesised and aliased. Covers an explicit `Join(db.X.Where(…))` and a joined entity type with a global query
  filter.
- **Message:** when `SetProperty` values read other tables but the query needs the key-subquery form, the error now
  names the actual reason (paging, DISTINCT, GROUP BY, an outer/lateral join, or a source other than the table) instead
  of always "paging, DISTINCT or optional navigations".
- `SetProperty(o => o.Note, o => o.Customer.Name)` with a *required* navigation to a filtered entity still fails today
  because that navigation is joined as LEFT JOIN (review task Q-8, owned by the qexpr agent); the error now says "an outer
  or lateral join". Once Q-8 makes it an inner join, the update works through the fixed derived-table rendering
  (`ExecuteUpdate_with_a_value_from_a_filtered_navigation_works_or_names_the_real_reason` accepts both states).
- **Docs:** none required beyond PRD WRT-5 ("work on any query") staying true for inner joins; the docs agent may add to
  the ExecuteUpdate docs that values from navigations need a query of `Where` and inner joins only (no paging,
  DISTINCT, GROUP BY or optional navigations).

## W-8 Set-based writes wrap provider errors

- **Behavior:** a `DbException` from `ExecuteUpdateAsync`/`ExecuteDeleteAsync` is now thrown as `MicroUpdateException`
  ("EF Micro: ExecuteUpdate on 'Order' ('Orders') failed (SQLSTATE 23514). See the inner exception for details.") with
  the provider exception as `InnerException`, `EntityType` set and empty `KeyValues`. As for entity writes, the provider
  message is copied only with `EnableSensitiveDataLogging()`, and a provider error caused by cancellation becomes
  `OperationCanceledException`; other exceptions (including `OperationCanceledException`) pass through unchanged. The
  error is still logged (DIA-1) before it is wrapped. Shared code: `Update/WriteErrors.cs`.
- **Docs:** ARCHITECTURE §7 "Writes": the sentence "Provider errors are wrapped in `MicroUpdateException` …" applies to
  `ExecuteUpdate`/`ExecuteDelete` too (say so). The `MicroUpdateException` XML/API docs and any README error-handling
  section: "thrown when a write (entity write or ExecuteUpdate/ExecuteDelete) fails in the database".
- **PRD §11:** EF Core throws the raw provider exception from `ExecuteUpdate`/`ExecuteDelete`; EF Micro wraps it in
  `MicroUpdateException` (catch that, or inspect `InnerException`).

## W-9 TagWith on set-based writes

- **Behavior:** `TagWith` comments are now emitted before `ExecuteUpdateAsync`/`ExecuteDeleteAsync` statements, as for
  queries (`-- tag` lines and a blank line, same sanitising of line breaks and `*/`), on both providers and for both
  the simple and the key-subquery forms. The tags travel on the command's source `SelectExpression`.
- **Docs:** PRD QRY-12 needs no change (it is now true for set-based writes too). If the README/PRD lists where tags
  apply, add ExecuteUpdate/ExecuteDelete. Same as EF Core (it tags ExecuteUpdate/ExecuteDelete too).

## W-10 Keyless entities and set-based writes

- **Decision (made):** block. `ExecuteDeleteAsync`/`ExecuteUpdateAsync` on a keyless entity type (`[Keyless]`,
  `HasNoKey()`, with or without `ToView`) throw `InvalidOperationException` ("'X' is keyless and cannot be deleted
  with ExecuteDelete. Keyless entity types are read-only (MAP-8).") before any SQL is sent, matching entity writes.
  The misleading "SetProperty must select a mapped property" message for keyless updates is gone.
- **Docs:** PRD MAP-8 ("writes throw") is now true for all writes; the docs agent may spell out "including
  ExecuteUpdate/ExecuteDelete". **PRD §11:** EF Core allows `ExecuteDelete`/`ExecuteUpdate` on keyless entity types
  mapped to tables; EF Micro rejects every write to keyless types. Use a keyed entity type (or raw ADO.NET) for such
  tables.

## W-7 ExecuteUpdate and version counters

- **Decision (made):** `ExecuteUpdateAsync` increments the entity type's application-managed version counter
  (`[ConcurrencyCheck]` int/long, CON-2) in the same statement (`SET … "Version" = "o"."Version" + 1`), unless a
  `SetProperty` call sets that property itself (then the given value or expression is used as is). So an `UpdateAsync`
  or `DeleteAsync` of an entity read before the `ExecuteUpdateAsync` fails with `MicroConcurrencyException` instead of
  silently overwriting the set-based change. Applies to the simple and the key-subquery forms. Row versions
  (`rowversion`/`xmin`) already change in the database by themselves. `ExecuteDeleteAsync` is unaffected.
- **Docs:** PRD CON-2 should say the counter is also incremented by `ExecuteUpdateAsync` (unless set explicitly). PRD
  §11 currently recommends combining `ExecuteUpdateAsync` and a token; update the wording: "`ExecuteUpdateAsync`
  increments version counters, so later `UpdateAsync` calls with stale entities fail". **Difference from EF Core**
  (PRD §11): EF Core's `ExecuteUpdate` does not touch concurrency tokens; EF Micro increments version counters (EF Core
  has no client-managed counters of this kind).

## W-12 Key values in MicroConcurrencyException messages

- **Behavior:** the `MicroConcurrencyException` message of `UpdateAsync`/`DeleteAsync` names the key values
  ("with key (Email = '…')") only when `EnableSensitiveDataLogging()` is on; otherwise it names the entity type and the
  possible reasons only. `KeyValues` (and `EntityType`) on the exception are always set. Matches how provider messages
  are treated (DIA-1 security rule).
- **Tests changed:** `EntityWriteTests.DeleteAsync_twice_throws_the_second_time` and
  `UpdateAsync_of_a_missing_row_throws_with_entity_type_and_key` asserted the old message (`ProductId = 3, Tag = '…'`,
  `Id = -42`); they now assert the values are not in the message (they are still checked on `KeyValues`).
- **Docs:** PRD CON-3 ("thrown with the entity type and key"): add "the key values are on `KeyValues`; the message
  includes them only with sensitive data logging". The security section (PRD §9 "Security") / DIA-1 can list exception
  messages next to logs as places where values appear only with sensitive data logging.

## W-11 Explicit values for generated columns

- **Decision (made):** keep the behavior. Store-generated values win: a property EF Micro treats as generated on add
  (identity-like keys by convention: a single `int`/`long`/`short` key that is not an FK; `[DatabaseGenerated(Identity)]`
  / `ValueGeneratedOnAdd()`; computed columns; row versions) is never sent by `InsertAsync`/`InsertRangeAsync`, even
  when the entity holds a non-default value, and the database value is written back over it. `ValueGeneratedOnAdd`
  columns are also never written by `UpdateAsync`. (Single `Guid` keys are client-generated version 7 Guids, MAP-10,
  and are sent.)
- **New:** an insert that fails with a NOT NULL violation (PostgreSQL SQLSTATE 23502, SQL Server error 515) on such a
  key now says so in the `MicroUpdateException` message: "'Item.Id' is a key that EF Micro treats as generated by the
  database (identity or default), so its value is not sent. If the column has no identity or default, mark the
  property [DatabaseGenerated(DatabaseGeneratedOption.None)] or configure ValueGeneratedNever() and assign the key
  yourself." The hint contains no data, so it is added with or without sensitive data logging. New provider SPI member
  `DatabaseProvider.GetNotNullViolationColumn(DbException)` (PostgreSQL: `PostgresException.ColumnName`; SQL Server:
  parsed from the 515 message, empty when the server language words it differently, in which case the hint is given
  whenever the entity has a store-generated key).
- **PRD §11 (difference from EF Core):** EF Core sends an explicit non-default value for a generated key (SQL Server
  needs `IDENTITY_INSERT`); EF Micro never sends values for store-generated columns and overwrites them with the
  database's. To insert explicit keys, configure the key `[DatabaseGenerated(DatabaseGeneratedOption.None)]` /
  `ValueGeneratedNever()`. Docs: PRD MAP-10/WRT-1 and the README "keys" section should state this; ARCHITECTURE §7
  "Writes" can mention the hint and the SPI member.
- **CI only:** `SqlServerGeneratedKeyIntegrationTests` (515 message parsing).

## A-3 Interceptors for every command

- **Behavior:** `IMicroCommandInterceptor` now runs for every command, as PRD DIA-4 says: queries (sync and async,
  each statement of a split query, scalar queries such as `CountAsync`, `FindAsync`), `ExecuteUpdateAsync`,
  `ExecuteDeleteAsync` and the entity writes (already covered). Before, only entity writes were intercepted.
- **Query semantics (record in docs):** `Operation` is `SELECT`, `TableName` is null, `BatchSize` 1. The executing hook
  runs before `ExecuteReader` and can change the command. The executed hook runs when the reader is closed;
  `RowsAffected` is the number of rows read and `Duration` includes reading. The failed hook runs only when executing the
  command fails (errors while reading rows, e.g. a shaper error, do not call it). Sync queries call the sync hooks.
  New internal helper `Diagnostics/QueryCommandInterception.cs` (allocates nothing when no interceptors are registered);
  the query log/span/metrics path (`MicroLogger.CommandExecuted`, "after the fact" span) is unchanged (A-5 is separate).
- **Set-based writes:** `ExecuteUpdateAsync`/`ExecuteDeleteAsync` now run inside the same `CommandScope` as entity
  writes: interceptors, a span that is current while the command runs (named e.g. `UPDATE Orders`, with
  `db.collection.name` and `db.operation.name` = `UPDATE`/`DELETE`), metrics with the operation and table, and the
  log line. W-3 (SQL Server `SELECT @@ROWCOUNT`) and W-8 (error wrapping) are kept.
- **Docs:** PRD DIA-4 is now true as written; ARCHITECTURE §7 "Diagnostics" should say interceptors cover queries
  (hooks around the reader's lifetime) and set-based writes use `CommandScope`; README interceptor section can list
  the covered operations and the query semantics above.
- **CI only:** `SqlServerInterceptorCoverageTests`.

## W-13 Smaller write issues (non-transaction parts)

- **Inserted row count (fixed):** inserts without read-back now check the number of inserted rows. PostgreSQL uses the
  command's affected rows (the INSERTs' own rows, not trigger rows); SQL Server now appends `SELECT @@ROWCOUNT;` after
  every INSERT without read-back (same reasons as W-3: NOCOUNT, trigger rows) and reads the counts per statement. A
  row a `BEFORE INSERT` trigger (returning NULL), an `INSTEAD OF` trigger or a rule skipped makes `InsertAsync` /
  `InsertRangeAsync` throw `MicroUpdateException` ("the database inserted 0 rows instead of 1. A trigger or rule may
  have skipped the row …"); the range is rolled back like any failed range (TX-1). Same behavior as EF Core, which
  checks the rows affected of every insert. Tests changed: SQL Server insert SQL expectations
  (`SqlServerSqlTests.Insert_without_generated_values_has_no_output`, `…Insert_with_client_generated_guid_key_sends_the_key`,
  `SqlServerWriteSqlTests.Insert_batch_without_generated_values`) gained `SELECT @@ROWCOUNT;`.
- **Failing row of a range (fixed where the provider tells):** new public `MicroUpdateException.EntityIndex` (int?).
  When a batch reads results per statement (generated values read back, or SQL Server's per-statement row counts), a
  provider error or a missing row is attributed to the statement being read, so the exception carries that entity's
  index in the range and its `KeyValues`, and the message says "the 'Order' at index 3 of the range". PostgreSQL
  batches without read-back run as one `ExecuteNonQuery`, and Npgsql does not say which statement failed
  (`PostgresException.BatchCommand` is null for multi-statement commands; checked), so there `EntityIndex` stays null
  and the row-count message names the index range of the batch. A one-row batch always names its entity.
- **Write filter with a navigation (fixed):** a filter with `applyToWrites: true` that reads a navigation (reference
  or collection) is now a model validation error ("The query filter 'X' on 'Y' is applied to writes … but uses the
  navigation 'Z' (FLT-5) …"), reported on first use of the context (also for queries), not at the first write. The
  write-time check stays as a fallback. Test changed: `WriteSqlTests.Write_filters_that_use_navigations_are_not_supported_yet`
  expected `NotSupportedException` at `DeleteAsync`; it now expects the model `InvalidOperationException` on a query.
  Docs: PRD FLT-5 / MAP-11 can say this is validated with the model.
- **MaxBatchSize vs WRT-2 (docs only):** PRD WRT-2 says "as few batched statements as the provider's parameter limits
  allow", but rows per command are also capped by `DatabaseProvider.MaxBatchSize` (default 42, like EF Core's SQL
  Server default). Suggested PRD wording: "as few batched statements as the parameter limit and `MaxBatchSize`
  (default 42 rows) allow". No code change.
- **SQL Server `HasTrigger` table variables (verified, no change):** the table variable columns already use the
  property's store type with its configured facets (`HasPrecision`, `HasMaxLength`, `IsUnicode`, `HasColumnType`);
  new test `TriggerTableVariableTests`. Unconfigured properties use the defaults (e.g. `decimal(18,2)`), so a
  generated `decimal(10,4)` column read back through a table variable is rounded unless its precision is configured
  — the same rule as for parameters. Docs: state "configure the store facets of generated columns on tables with
  triggers". (EF Core has the same behavior.)
- **SQL Server `ExecuteUpdate` under NOCOUNT:** fixed in W-3.
- **SQL Server `DateTime` literals against `datetime` columns (not changed, types area):** inlined `DateTime` constants
  use 7 fractional digits (`datetime2`), which a `datetime` column cannot compare exactly. Belongs to the type
  mapping/literal code (types agent); leave for them or document "map `datetime` columns with `HasColumnType("datetime")`".
- **Sequential GUIDs for `uniqueidentifier` keys (not changed, PRD conflict):** PRD MAP-10 requires
  `Guid.CreateVersion7()`. SQL Server sorts `uniqueidentifier` by bytes 10–15 first, so version 7 keys are not
  index-sequential there (index fragmentation). EF Core uses a SQL-Server-ordered sequential generator instead.
  Not changed because it contradicts MAP-10; for the PRD owner: either keep v7 and document "on SQL Server use
  `HasDefaultValueSql("NEWSEQUENTIALID()")` + `ValueGeneratedOnAdd()` for clustered GUID keys", or amend MAP-10 to
  let the SQL Server provider generate SQL-Server-ordered GUIDs.
- **Not mine (transaction items):** in-memory version counter after a caller rollback, `UseTransaction(external)`
  state, failed `CommitAsync`, unregistered caller transactions, split queries without a transaction — tx agent.
- **CI only:** `SqlServerInsertResultIntegrationTests` (per-statement `SELECT @@ROWCOUNT` and error attribution on a
  real server, NOCOUNT).
