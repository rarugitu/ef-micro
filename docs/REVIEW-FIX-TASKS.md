# EF Micro review: fix tasks

Work list for agents fixing the findings of the review of commit `b863a0d`. The human summary is [REVIEW-FINDINGS.md](REVIEW-FINDINGS.md). Each task below is self-contained: symptom, repro, expected result, where to look, and what "done" means.

## Rules for working on these tasks

1. **Reproduce first.** Write a failing test from the repro before changing code. Line numbers are from `b863a0d` and may have moved; if a repro no longer fails, say so and stop instead of changing code.
2. **One task per commit** (or a small group that shares a root cause, as noted under "Related"). Put the task ID in the commit message.
3. **Tests.** Every fix needs a regression test: unit tests in `tests/Rarugitu.EfMicro.Tests`, database tests in `tests/Rarugitu.EfMicro.IntegrationTests`, generator tests in `tests/Rarugitu.EfMicro.Generator.Tests`. Query-result fixes need a test that compares against LINQ to Objects on the same data.
4. **Both providers.** Fix PostgreSQL and SQL Server together. SQL Server does not run on the arm64 dev sandbox: its integration tests run only in CI (`EFMICRO_SQLSERVER=1`). Locally, assert on `ToQueryString()` text and parameter facets, and let CI confirm.
5. **Docs.** When a task says "Docs", update the doc in the same commit. If the decision is to keep the behavior, document it (PRD §11 for differences from EF Core) rather than leave the mismatch.
6. **Do not weaken a check to make a test pass.** If a fix needs a design decision listed under "Decision needed", stop and ask.
7. **Repo rules.** No direct pushes to `main`; work on a branch. The repo uses SHA-256 object IDs.
8. **Verification status** on each task:
   - `reproduced`: re-run by the lead reviewer on PostgreSQL 15.
   - `sub-review`: found and run by a sub-review, not re-run.
   - `code-reading`: not executed.
   - `sql-server-unverified`: SQL Server behavior inferred from SQL text or parameter state.

## Suggested order

1. S-1, Q-1, Q-2, Q-3, Q-4, Q-5, Q-6 (silent wrong data).
2. S-2, S-3, S-4, S-5, S-6.
3. W-1 … W-6.
4. G-1, G-2, G-3, R-1.
5. Everything else, then D-* (docs).

---

## Q: queries

### Q-1 Join / SelectMany after Take, Skip, Distinct or GroupBy is not pushed into a subquery
- **Severity:** high. **Status:** reproduced.
- **Repro:**
  ```csharp
  db.Customers.OrderBy(c => c.Id).Take(2)
    .Join(db.Orders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Id, OrderId = o.Id })
  ```
  SQL: `SELECT ... FROM "Customers" AS "c" INNER JOIN "Orders" AS "o" ON ... ORDER BY "c"."Id" LIMIT @__p_0`. Returned 2 rows; LINQ gives 5.
- **Other failing shapes:**
  - `.Take(2).SelectMany(c => c.Orders)` (also query-syntax `from..from`, `LeftJoin`, `GroupJoin` + `DefaultIfEmpty`);
  - `.Skip(1).Join(...)`: 5 rows instead of 3;
  - `db.Orders.Select(o => o.CustomerId).Distinct().Join(db.Orders, id => id, o => o.CustomerId, (id, o) => id)`: `SELECT DISTINCT` over the join, 2 rows instead of 3;
  - `db.Customers.GroupBy(c => c.Tier).Select(g => new { g.Key, C = g.Count() }).Join(db.Customers, x => x.Key, c => c.Tier, (x, c) => new { x.Key, x.C })`: `GROUP BY` over the join, `C = 4` instead of `2`.
- **Fine today:** `RightJoin`, `Take(n).Where(...).Join(...)`, reference navigations.
- **Where:** `src/Rarugitu.EfMicro/Query/Translation/QueryTranslator.cs:501` (pushdown only for `JoinType.Right`), `:522` (`AddJoin`), `:631` (`SelectMany` appends to `outer.Select.Tables`). `ShapedQuery.cs:61-63` has `CanAddJoins`, which is not consulted.
- **Expected:** when the outer query has `LIMIT`/`OFFSET`, `DISTINCT`, `GROUP BY` or a set operation, wrap it in a derived table before adding a join.
- **Done when:** all shapes above match LINQ to Objects on both providers.

### Q-2 Client code in the final projection reads empty collections
- **Severity:** high. **Status:** reproduced.
- **Repro:**
  ```csharp
  static int CountOrders(Customer c) => c.Orders.Count;
  db.Customers.Include(c => c.Orders).Select(c => new { c.Id, N = CountOrders(c) })   // N = 0 for all
  db.Customers.Select(c => new { c.Id, S = string.Join(",", c.Orders.Select(o => o.Id)) })   // S = ""
  ```
  Also: `c.Orders.Select(o => o.Id).ToList().Count` gives 0; a DTO constructor that reads the list sees it empty; `c.Orders.Max(o => LocalFn(o.Qty))` throws "Sequence contains no elements". Sync, async, streaming, `First`/`Single` and `AsSplitQuery` are all affected. The SQL is correct.
- **Where:** `src/Rarugitu.EfMicro/Query/Execution/QueryExecutor.cs:422` runs the shaper (including the client part) on the first row of a root; collections are filled afterwards (`:426`).
- **Expected:** run the client part of the projection only after all rows of the root are read, or reject projections whose client part consumes a collection.
- **Decision needed:** buffering per root versus a translation error. Buffering matches PRD QRY-8.
- **Done when:** the repros return what LINQ to Objects returns, in single and split mode.

### Q-3 NULL in Distinct / GroupBy / Union columns: rows dropped or exception
- **Severity:** high. **Status:** reproduced.
- **Repro (child collection):** `db.Customers.Select(c => new { c.Id, L = c.Orders.Select(o => o.ShipperId).Distinct().ToList() })` returns `[1,2]` where `[null,1,2]` is expected; a customer whose only values are NULL gets `[]`. Same for `GroupBy(o => o.ShipperId)` (NULL-key group lost) and `Union`.
- **Repro (root):** `db.Orders.Select(o => new { o.ShipperId }).Distinct().Select(x => new { x.ShipperId, Ids = db.Orders.Where(o => o.ShipperId == x.ShipperId).Select(o => o.Id).ToList() })` throws `InvalidOperationException: EF Micro: a result row has a NULL identifier.` Also `db.Customers.Include(c => c.Orders).Distinct()` when a column is NULL. With `AsSplitQuery()` the NULL row silently gets an empty list.
- **Where:** identifier = all Distinct columns / group keys / set-operation columns (`QueryTranslator.cs:322`, `:694`, `:758`). `KeyReader.Read` returns null if any part is NULL (`src/Rarugitu.EfMicro/Query/Execution/EntityMaterializer.cs:365-389`). Child rows skipped at `ShaperRuntime.cs:398`; root throws at `QueryExecutor.cs:411`.
- **Expected:** NULL is a valid identifier part for non-entity identifiers; "no child row" must be detected another way (for example a marker column from the LEFT JOIN).
- **Done when:** repros match LINQ to Objects in single and split mode.

### Q-4 Parentheses dropped for right operands of equal precedence
- **Severity:** high. **Status:** reproduced (PostgreSQL); sql-server-unverified for the `&`/`+` case.
- **Repro:**
  - `n.Id * (n.I / n.J)` emits `"n"."Id" * "n"."I" / "n"."J"`;
  - `n.Id * (n.I % n.J)` emits `"n"."Id" * "n"."I" % "n"."J"`;
  - `n.I | (n.J & n.Id)` emits `"n"."I" | "n"."J" & "n"."Id"`;
  - SQL Server only: `n.I & (n.J + n.Id)` emits `[n].[I] & [n].[J] + [n].[Id]`; T-SQL gives `&`, `|`, `^` the precedence of `+`/`-`.
- **Where:** `src/Rarugitu.EfMicro/Query/Sql/QuerySqlGenerator.cs:664-680`, `:689-691` (`IsAssociative` drops parentheses whenever the parent is `*`, `&` or `|`, whatever the child operator), `:694-716` (one precedence table for all dialects).
- **Expected:** keep parentheses unless parent and child are the same associative operator; per-dialect precedence or always parenthesise mixed bitwise/arithmetic.
- **Done when:** a property-style test over random integer expression trees matches C# results on PostgreSQL, and SQL Server text is parenthesised for mixed operators.

### Q-5 `^` on PostgreSQL is exponentiation
- **Severity:** high. **Status:** reproduced.
- **Repro:** `db.Nums.Where(n => (n.I ^ 2) == 1)` emits `"n"."I" ^ 2 = 1`; returns rows with `I = 1` instead of `I = 3`. In a projection: `InvalidCastException` (`double precision`).
- **Where:** `QuerySqlGenerator.cs:794` (`ExclusiveOr => "^"`), no PostgreSQL override.
- **Expected:** `#` on PostgreSQL for integer XOR. `bool ^ bool` already works; keep it.

### Q-6 `GetValueOrDefault()` on unlisted types becomes `COALESCE(col, NULL)`
- **Severity:** high. **Status:** reproduced.
- **Repro:** `db.Customers.Where(c => c.OptTier.GetValueOrDefault() == Tier.Bronze)` emits `COALESCE("c"."OptTier", NULL) = 0`; NULL rows do not match. Same for `DateOnly?`. In a projection: "the query returned NULL for … non-nullable type".
- **Where:** `src/Rarugitu.EfMicro/Query/Translation/QueryTranslator.Sql.cs:1096-1103`, `DefaultValue` at `:1129-1132`.
- **Expected:** a typed default literal for every mapped value type (through the type mapping and converter), or a translation error when none can be produced.

### Q-7 Min / Max / OrderBy on string-stored enums compare names
- **Severity:** high (doc mismatch). **Status:** reproduced.
- **Repro:** enum `Pending=0, Shipped=1, Cancelled=2` with `HasConversion<string>()`: `Max` gives `Shipped`, `Min` gives `Cancelled`, `OrderBy` sorts alphabetically. `o.Status > OrderStatus.Pending` is correctly rejected.
- **Docs:** `docs/PRD.md:436` says ordering comparisons are rejected.
- **Decision needed:** reject `Min`/`Max`/`OrderBy` too (matches the PRD), or allow and document.

### Q-8 Required navigation to an entity with a query filter becomes LEFT JOIN
- **Severity:** medium. **Status:** reproduced. Deliberate per the comment at `QueryTranslator.Navigation.cs:111-115`.
- **Repro:** `db.DocRefs.Where(r => r.Doc.Title != "a")` returns refs whose doc is soft-deleted (`... LEFT JOIN (filtered Docs) ... WHERE "d1"."Title" <> 'a' OR "d1"."Title" IS NULL`). `Select(r => r.Doc.TenantId)` throws a NULL error; `Include(r => r.Doc)` leaves `Doc` null.
- **Docs:** PRD REL-2 says INNER when required. EF Core uses INNER and warns at model validation.
- **Decision needed:** INNER JOIN, or keep and document in PRD §11 plus a model warning.

### Q-9 GroupBy on a constant emits no GROUP BY
- **Severity:** medium. **Status:** reproduced.
- **Repro:** `db.Orders.Where(o => o.Id < 0).GroupBy(o => 1).Select(g => new { C = g.Count(), S = g.Sum(o => o.Total) })` returns one row `{0, 0}`; LINQ returns none. With `g.Max(...)` it throws the NULL-result error.
- **Where:** `QueryTranslator.cs:669`.

### Q-10 Filtered Include with a navigation in the predicate emits invalid SQL
- **Severity:** medium. **Status:** reproduced.
- **Repro:** `db.Customers.Include(c => c.Orders.Where(o => o.Shipper!.Name == "DHL"))` → `... LEFT JOIN "Orders" AS "o" ON ... AND "s"."Name" = 'DHL' LEFT JOIN "Shippers" AS "s" ...` → `42P01 missing FROM-clause entry for table "s"`.
- **Expected:** valid SQL (join order or a lateral/derived table), or a translation error.

### Q-11 Expressions the translator accepts that fail in the database or driver
- **Severity:** medium. **Status:** reproduced on PostgreSQL unless noted. Each should either translate correctly or throw the standard translation error.
  - `(n.P & n.Q) == true` on `bool?` → 42883.
  - `e.At - e.MaybeAt.Value` and `(DateTime.UtcNow - e.At).TotalDays` → read as `DateTime`, `InvalidCastException ... 'interval'`.
  - `e.At + TimeSpan.FromDays(1)` → Npgsql "Writing values of type 'System.TimeSpan' is not supported for parameters having NpgsqlDbType 'TimestampTz'".
  - `List<DateTime>` with a Local or Unspecified value in `Contains` → raw Npgsql bind error (scalars are handled). `src/Rarugitu.EfMicro.PostgreSql/Query/NpgsqlQuerySqlGenerator.cs:110`.
  - `Max(c => c.Active)`, `Min(Guid?)` → "function max(boolean) does not exist".
  - SQL Server (sql-server-unverified): `g.Sum(c => c.Orders.Count)` → `SUM((SELECT ...))` (Msg 130); `GroupBy(c => c.Orders.Count)` → `GROUP BY (SELECT ...)` (Msg 144).

### Q-12 Results that differ from C# without an error
- **Severity:** medium/low. **Status:** reproduced on PostgreSQL.
  - `c.Name + c.Tier` (enum) → `"Alice2"`; C# gives `"AliceGold"`. `c.Name + c.Active` → `"Alicetrue"`.
  - `c.Active.ToString() == "True"` matches nothing (`CAST(... AS text) = 'True'`).
  - `(char)(n.Id + 64)` → `'6'` instead of `'A'` (sub-review).
  - `Trim()`/`TrimStart()`/`TrimEnd()` remove spaces only (`btrim(x)`; `LTRIM(RTRIM(x))`).
  - `g.Select(o => o.Note).Distinct().Count()` → `COUNT(DISTINCT ...)` ignores NULL.
  - `(int)o.Total` rounds on PostgreSQL (`CAST(... AS integer)`), truncates in C# and on SQL Server. Same for `(long)decimal`, `(int)double`.
  - Join on anonymous composite keys uses plain `=`; LINQ to Objects matches null members (sub-review).
  - SQL Server text (sql-server-unverified): `Length` → `LEN` (ignores trailing spaces); `IndexOf(param)` → `CHARINDEX(@p, v) - 1` gives -1 for `""`; `Convert.ToInt32(decimal)` → `CAST(... AS int)`.
- **Decision needed per item:** fix, reject, or document in PRD §11.

### Q-13 SQL Server OPENJSON lists: TimeOnly loses seconds, DateOnly is locale-formatted
- **Severity:** medium. **Status:** sub-review, sql-server-unverified (visible in SQL text).
- **Repro:** more than ~2,000 values in `times.Contains(e.T)` → JSON `["01:02", ...]` with `WITH ([value] time '$')`; `DateOnly` → `"01/13/2024"`.
- **Where:** `src/Rarugitu.EfMicro/Query/Execution/QueryPlan.cs:198` (`IFormattable.ToString(null, InvariantCulture)` fallback).
- **Expected:** ISO 8601 round-trip formats (`HH:mm:ss.fffffff`, `yyyy-MM-dd`).

### Q-14 Missing translations and poor messages
- **Severity:** low. **Status:** reproduced unless noted.
  - Not translated: `string.Compare`/`CompareTo`; `char` overloads of `Contains`/`StartsWith`/`EndsWith`/`IndexOf`/`Replace`/`Trim`; `p.Name[0]`; `ToUpperInvariant`/`ToLowerInvariant`; `StringComparison` overloads; `(a - b).TotalDays` and other date differences (PRD PRV-4); `.ToArray()` in a collection projection.
  - `c.Name + '!'` → "the constant '!' has no type mapping. This is a bug in the query translator."
  - `~n.I` → "there is no store type for values of type 'Int32'" (sub-review).
  - `db.Orders.Select(o => new { N = db.Customers.First(c => c.Id == o.CustomerId).Name })` → "this single-result subquery has no outer query to attach to."
  - `g.All(pred)` in a group projection → "groups cannot be returned from a query" (sub-review).
  - `SumAsync(r => r.ByteProp)` → "'Sum' needs a scalar value" (see M-1).
  - `FindAsync(null)` / `FindAsync(new object?[] { null })` → wrapped `NullReferenceException`.
  - `IgnoreQueryFilters(["Nope"])` with an unknown name is ignored silently.

---

## S: isolation, mapping correctness, security

### S-1 Query filters bind to the first context instance unless the lambda captures `this`
- **Severity:** high (cross-tenant read and write). **Status:** reproduced.
- **Repro:**
  ```csharp
  sealed class OrderConfig(Db db) : IEntityTypeConfiguration<Order> {
      public void Configure(EntityTypeBuilder<Order> b) => b.HasQueryFilter(o => o.TenantId == db.TenantId);
  }
  // OnModelCreating: model.ApplyConfiguration(new OrderConfig(this));
  ```
  Create context A (tenant 1), then context B (tenant 2). B's queries send `@__ef_filter_TenantId_0 = 1`. Same when the filter is built in a static helper `Filters.Apply(model, this)`. With `applyToWrites: true`, tenant 2's `UpdateAsync` on tenant 1's row succeeded and `ExecuteDeleteAsync()` deleted tenant 1's rows.
- **Works today:** `HasQueryFilter(o => o.TenantId == TenantId)` written inside the context (captures `this` as a direct constant).
- **Where:** `src/Rarugitu.EfMicro/Query/Translation/FilterParameterizer.cs:61-64` (`ContextReplacer.VisitConstant` replaces only constants whose value *is* a `MicroContext`); `src/Rarugitu.EfMicro/Query/ParameterExtractor.cs:327-333` (`ContextRebinder`), `:177`.
- **Expected:** replace any sub-expression that evaluates to the model-building context instance, including member access on closure objects (`closure.db`, `config.db`), as EF Core does (it replaces every expression of the context type). If a filter references the context in a way that cannot be rebound, fail model validation rather than freeze the first instance.
- **Done when:** the repro and the helper variant return per-instance values for reads and write filters; a test covers a case that cannot be rebound and asserts a clear error.

### S-2 Configuration classes: applied to other contexts, or silently not applied
- **Severity:** high. **Status:** reproduced.
- **Repro A:** `ShopDb.OnModelCreating` calls `ApplyConfiguration(new ShopOrderConfiguration())`; `ArchiveDb` calls `ApplyConfiguration(new ArchiveOrderConfiguration())` (which sets `ToTable("orders_archive")`, `Ignore(o => o.InternalNote)`, `HasQueryFilter(o => o.IsArchived)`). `ShopDb.Orders` SQL: `SELECT "o"."Id", "o"."IsArchived" FROM "orders" AS "o" WHERE "o"."IsArchived"`.
- **Repro B:** a `ProductConfiguration` with `ToTable("products_cfg")` is applied for a plain context but silently not for `GenericDb<T>` or a context that also has `private MicroSet<Secret>` where `Secret` is a private nested class. No diagnostic.
- **Where:** `src/Rarugitu.EfMicro.Generator/MicroSourceGenerator.cs:90-97`; `src/Rarugitu.EfMicro.Generator/ModelExtractor.cs:44-65` (`canRegister`); `src/Rarugitu.EfMicro/Infrastructure/ContextServices.cs:76`.
- **Decision needed:** auto-apply is documented only in `docs/diagnostics.md:84`. Options: (a) keep auto-apply but skip any entity for which the context applies a configuration by hand, and emit a diagnostic when a context cannot be registered; (b) make it opt-in (`modelBuilder.ApplyConfigurationsFromAssembly()` handled by the generator).
- **Related:** G-4, G-7.
- **Docs:** README and PRD §11 must describe the rule.

### S-3 `HasColumnType` / `[Column(TypeName)]` only rename the store type
- **Severity:** high. **Status:** reproduced on PostgreSQL; SQL Server by parameter inspection (sql-server-unverified).
- **Symptoms:**
  - SQL Server: `decimal` with `HasColumnType("decimal(19,4)")` or `"money"` → `SqlParameter` `Precision=18, Scale=2`. SqlClient's `TdsParser.AdjustDecimalScale(1.23456m, 2)` returns `1.23`, so writes and comparisons round. `ToQueryString()` prints `DECLARE ... decimal(19,4)`, hiding it. Only `[Precision]`/`HasPrecision`/`Properties<decimal>().HavePrecision` work.
  - SQL Server: plain `decimal` defaults to `decimal(18,2)` with no warning. Parameters not compared with a column also get 18/2 (`o.Qty * rate` with `rate = 0.12345m`); `(decimal)n.F` → `CAST(... AS decimal(18,2))`.
  - SQL Server: `varchar(50)`/`char(10)` → `NVarChar(4000)` parameter and `N'..'` literals; `datetime` → `DateTime2` parameter and 7-digit literals.
  - PostgreSQL: `jsonb` on `string`: insert/update fail 42804, compare fails 42883. `citext`: `== param` is case-sensitive (0 rows; plain SQL gives 1). Native enum with `HasConversion<string>()` fails (sub-review).
  - PostgreSQL: `timestamp without time zone` / `date` mapped to `DateTime`: read gives `Kind=Unspecified`, writing that value back throws; with session `TimeZone=Europe/Warsaw`, `2026-07-02T23:30:05Z` is stored as `2026-07-03 01:30:05`.
- **Where:** `src/Rarugitu.EfMicro.SqlServer/Storage/SqlServerTypeMappingSource.cs:35-44`, `:63-68`, `:159-170`; `src/Rarugitu.EfMicro.PostgreSql/Storage/NpgsqlTypeMappingSource.cs:36-45`, `:149-159`; `src/Rarugitu.EfMicro/Storage/TypeMapping.cs:87` (`WithFacets`).
- **Expected:** parse the store type name and pick the mapping from it (base name plus facets): `decimal(p,s)`/`numeric`/`money`/`smallmoney`, `varchar`/`char`/`nvarchar`/`nchar`/`text`, `datetime`/`smalldatetime`/`datetime2(n)`/`date`, PostgreSQL `jsonb`/`json`/`citext`/`timestamp`/`date`/`uuid`/…; for an unknown name send the parameter without forcing a conflicting `DbType` (PostgreSQL: `NpgsqlDbType.Unknown` or `DataTypeName`). For SQL Server `decimal` without precision, do not set a scale that truncates (or validate and warn at model build).
- **Done when:** integration tests exist for every listed store type on both providers (there are none today: nothing in `tests/` uses `HasColumnType` or `[Column(TypeName)]`), and `ToQueryString()` declares what is actually sent.
- **Docs:** MAP-9, `PropertyBuilder.cs:26` XML doc, the decimal default.

### S-4 Two navigations silently share one FK property
- **Severity:** high. **Status:** reproduced.
- **Repro:** `class Order { int Id; int CustomerId; Customer? Customer; Customer? Payer; }`. Model builds; both joins use `CustomerId`; `Payer` loads the customer.
- **Where:** `src/Rarugitu.EfMicro/Metadata/Building/ModelFinalizer.cs:550-595` (the `<Principal>Id` fallback never checks whether the property is already taken).
- **Expected:** the "no foreign key property" validation error for the second navigation.

### S-5 Literals are inlined into SQL text
- **Severity:** medium-high. **Status:** reproduced.
- **Symptoms:**
  - Every `ConstantExpression` (including `Expression.Constant(userInput)` built at run time, and `new DateTime(...)`) is rendered as a SQL literal with only `'` doubled. With PostgreSQL `standard_conforming_strings=off`, the value `\'; DROP TABLE "Victims"; --` dropped the table.
  - Inlined values appear in the "Executed DbCommand" log and in `db.query.text` with sensitive-data logging off.
  - Each distinct constant is a new query shape (see A-2).
- **Expected:** send string, binary, date/time, decimal and Guid constants as parameters (keep inlining for `null`, booleans, small integers and enum values if plan quality needs it), or at minimum escape per dialect (`E''` strings on PostgreSQL) and mask literals in logs/traces.
- **Decision needed:** which constants stay inline.
- **Docs:** PRD Security (`docs/PRD.md:393`), `docs/ARCHITECTURE.md:192`.

### S-6 PostgreSQL inline TimeSpan of 24 h or more renders a wrong literal
- **Severity:** high, narrow trigger. **Status:** reproduced.
- **Repro:** `Where(j => j.Timeout == new TimeSpan(30, 0, 0))` → `INTERVAL '1.06:00:00'`; 0 rows, 1 with a variable. Negative values give 22007 (sub-review).
- **Where:** `src/Rarugitu.EfMicro.PostgreSql/Storage/NpgsqlTypeMappingSource.cs:273` (`ToString("c")`).
- **Expected:** `INTERVAL '1 day 06:00:00'` style or ISO 8601 duration. Check the SQL Server `time` literal for the same values (sql-server-unverified). Moot if S-5 parameterises it; still fix the literal.

---

## W: writes and transactions

### W-1 InsertRangeAsync is not atomic in a TransactionScope when the connection is not enlisted
- **Severity:** high. **Status:** reproduced on PostgreSQL.
- **Repro:** connection string with `Enlist=false`; `using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled)`; `InsertRangeAsync` of 60 rows where row 50 violates a unique index; scope not completed. 42 rows remain.
- **Where:** `src/Rarugitu.EfMicro/Storage/ConnectionManager.cs:334-337` returns `AtomicWriteKind.None` whenever `Transaction.Current` is set, without checking that the connection is enlisted.
- **Expected:** start a local transaction (or savepoint) unless the connection is actually enlisted in the ambient transaction.

### W-2 PostgreSQL: failed single-row write aborts the user's transaction and CommitAsync returns normally
- **Severity:** high. **Status:** reproduced.
- **Repro:** `BeginTransactionAsync`; `InsertAsync(a)`; `try { await InsertAsync(duplicate); } catch (MicroUpdateException) { }`; next statement fails with 25P02; `CommitAsync()` throws nothing and nothing is persisted.
- **Where:** `src/Rarugitu.EfMicro/Update/UpdatePipeline.cs:71-75` (savepoint only for ranges of 2+ rows).
- **Expected (both):** (a) wrap single-row writes inside a user transaction in the same savepoint as ranges, as `docs/ARCHITECTURE.md:135` already claims; (b) make `CommitAsync` throw when the transaction is in a failed state (PostgreSQL answers `ROLLBACK` to `COMMIT`).
- **Related:** each failed range leaves `__EFMicroSavepoint` defined (`ConnectionManager.cs:500-510`, sub-review); release it after rollback.

### W-3 SQL Server concurrency detection trusts ADO.NET rows-affected
- **Severity:** high impact, conditional. **Status:** code-reading, sql-server-unverified.
- **Symptom:** `rows = await command.ExecuteNonQueryAsync()` then `if (rows == 0)` at `src/Rarugitu.EfMicro/Update/UpdatePipeline.cs:530`. Under `SET NOCOUNT ON` SqlClient returns `-1`: a conflicting UPDATE/DELETE is reported as success and the in-memory version counter is incremented. Without `HasTrigger`, rows affected by triggers are added to the count and can hide a 0-row conflict.
- **Where:** also `src/Rarugitu.EfMicro.SqlServer/Update/SqlServerUpdateSqlGenerator.cs:19-25`.
- **Expected:** always get the count from the statement (`OUTPUT` or `SELECT @@ROWCOUNT`), as the `HasTrigger` path does; treat a negative count as an error.
- **Done when:** a unit test with a fake `DbCommand` returning `-1` fails the write, and a CI integration test runs an update conflict with `SET NOCOUNT ON` and with an `AFTER UPDATE` trigger.

### W-4 Disposing a context while an operation runs inside its transaction hangs
- **Severity:** medium-high. **Status:** reproduced.
- **Repro:** `await db.BeginTransactionAsync(); var t = db.Slows.InsertAsync(x);` (0.5 s `BEFORE INSERT` trigger); `await Task.Delay(100); await db.DisposeAsync();` → never returns; the insert fails with an Npgsql `ArgumentOutOfRangeException`; the session stays `idle in transaction`.
- **Where:** `src/Rarugitu.EfMicro/MicroContext.cs:98-124`, `src/Rarugitu.EfMicro/MicroTransaction.cs:73-126` dispose the `DbTransaction` without consulting the busy guard.
- **Expected:** dispose must not deadlock: throw a clear `InvalidOperationException` when an operation is in flight, or wait for it and then roll back.

### W-5 ExecuteUpdateAsync / ExecuteDeleteAsync emit invalid SQL when a joined source is a subquery
- **Severity:** medium. **Status:** reproduced (explicit `Where` source); the "joined entity has a global filter" variant is sub-review.
- **Repro:** `db.Ords.Join(db.Custs.Where(c => c.IsBlocked), o => o.CustomerId, c => c.Id, (o, c) => o).ExecuteDeleteAsync()` → `DELETE FROM "Ords" AS "o" USING SELECT ... WHERE "o"."CustomerId" = "c0"."Id";` → 42601. SQL Server renders `INNER JOIN SELECT ...`.
- **Where:** `src/Rarugitu.EfMicro/Query/Sql/QuerySqlGenerator.cs:337` (derived table parenthesised only when `_selectDepth > 1`), `:1145-1178`; `src/Rarugitu.EfMicro.SqlServer/Query/SqlServerQuerySqlGenerator.cs:134-139`.
- **Also:** `SetProperty(o => o.Note, o => o.Customer.Name)` fails with a misleading paging/DISTINCT message when `Cust` has a global filter (sub-review).

### W-6 In a TransactionScope an overlapping operation silently gets a second connection
- **Severity:** medium. **Status:** reproduced on PostgreSQL.
- **Repro:** in a scope: `InsertAsync(n)`, then `await foreach (var i in db.Items.Where(x => x.Id == n.Id).AsAsyncEnumerable()) await db.Items.UpdateAsync(i);` → `MicroConcurrencyException ... the row does not exist`. Variants (sub-review): self-blocking until command timeout; `TransactionAbortedException` / `55000 prepared transactions are disabled` at commit.
- **Where:** `src/Rarugitu.EfMicro/Storage/ConnectionManager.cs:42-91` (guard only for own/external transactions and user connections).
- **Expected:** the TX-3 "concurrent operation" error whenever an ambient transaction is active.

### W-7 ExecuteUpdateAsync bypasses version counters
- **Severity:** medium. **Status:** reproduced.
- **Repro:** read entity (Version 0); another context runs `Where(d => d.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(d => d.Note, "x"))`; `UpdateAsync(stale)` succeeds and overwrites.
- **Decision needed:** auto-increment `[ConcurrencyCheck]` integer counters in `ExecuteUpdateAsync`, or document (PRD §11 currently recommends both together).

### W-8 Set-based writes throw raw provider exceptions
- **Severity:** low-medium. **Status:** reproduced (`PostgresException` 42601 surfaced raw).
- **Where:** `src/Rarugitu.EfMicro/Query/Execution/QueryExecutor.cs:263-283`.
- **Expected:** `MicroUpdateException` as for entity writes (ARCHITECTURE §7), or fix the doc.

### W-9 TagWith is dropped on set-based writes
- **Severity:** low. **Status:** reproduced.
- **Where:** `src/Rarugitu.EfMicro/Query/Translation/QueryTranslator.Write.cs:67`, `:105`, `:124`. PRD QRY-12.

### W-10 Keyless entities: ExecuteDeleteAsync works, ExecuteUpdateAsync message is misleading
- **Severity:** low. **Status:** reproduced (delete); sub-review (update message "SetProperty must select a mapped property").
- **Where:** `QueryTranslator.Write.cs:132-134`. PRD MAP-8 says "writes throw".
- **Decision needed:** block or allow and fix the PRD.

### W-11 Explicit values for generated columns are silently dropped
- **Severity:** medium. **Status:** reproduced.
- **Symptoms:** `InsertAsync(new Item { Id = 5000 })` on an identity key stores the database value and overwrites the entity. A `ValueGeneratedOnAdd` column ignores the supplied value on insert and is never written by `UpdateAsync`. An `int Id` on a table without identity fails with a bare 23502 and no hint to use `[DatabaseGenerated(None)]`.
- **Where:** `src/Rarugitu.EfMicro/Metadata/Building/ModelFinalizer.cs:708-728`; `src/Rarugitu.EfMicro/Update/UpdatePipeline.cs:231-261`, `:621-629`.
- **Decision needed:** send explicit non-default values as EF Core does (SQL Server needs `IDENTITY_INSERT`), or keep and document in PRD §11 and add the hint to the 23502/515 error.

### W-12 MicroConcurrencyException messages contain key values with sensitive logging off
- **Severity:** low-medium. **Status:** reproduced (`Email = 'secret.person@example.com'`).
- **Where:** `src/Rarugitu.EfMicro/Update/UpdatePipeline.cs:547-563`, `:745-767`.
- **Expected:** honour `IsSensitiveDataLoggingEnabled`; key values stay available on the exception's properties.

### W-13 Smaller write issues
- **Status:** sub-review unless noted.
  - Inserted row count is not checked when nothing is read back: a `BEFORE INSERT` trigger returning NULL makes `InsertAsync` succeed with no row (`UpdatePipeline.cs:142-145`).
  - After the caller rolls back, the in-memory version counter stays incremented (`UpdatePipeline.cs:536-540`).
  - A write filter with a navigation throws `NotSupportedException` at the first write, not at model validation.
  - `UseTransaction(external)` leaves `CurrentTransaction` null; after a failed `CommitAsync` the context is stuck until the transaction is disposed; with an unregistered caller transaction on a user connection `InsertRangeAsync` throws a raw provider error.
  - A failed range's `MicroUpdateException` has empty `KeyValues` and no row index.
  - PRD WRT-2 says "as few batched statements as the provider's parameter limits allow"; default `MaxBatchSize` is 42 (`src/Rarugitu.EfMicro/Providers/DatabaseProvider.cs:43`).
  - SQL Server (sql-server-unverified): `HasTrigger` table variables use model types (`decimal(18,2)`); `ExecuteUpdateAsync` may return -1 under NOCOUNT; inlined `DateTime` literals with 7 digits against `datetime` columns; version-7 GUID keys are not index-sequential for `uniqueidentifier`.
  - Split queries run without a transaction (reproduced by reading `QueryExecutor.cs`): document, or wrap in a snapshot/repeatable-read transaction on request.

---

## M: model building and materialization

### M-1 `byte` (PostgreSQL), `sbyte`, `ushort`, `char` cannot be compared in queries
- **Severity:** medium. **Status:** reproduced.
- **Repro:** `Where(r => r.Grade == 'A')`, `r.ByteProp == 5`, `> 3`, arithmetic, `SumAsync(r => r.B)` → "a value-converted property ('Char') cannot be cast to 'Int32' in SQL". `.Equals`, list `Contains`, `OrderBy`, `GroupBy` work.
- **Where:** `src/Rarugitu.EfMicro/Query/Translation/QueryTranslator.Sql.cs:573-598` (`TranslateConvert` rejects any operand with a converter), with the `MapThrough` converters (`NpgsqlTypeMappingSource.cs:83-87`).
- **Expected:** for the built-in widening converters, strip the C#-inserted `Convert(x, Int32)` and compare in the store type; convert the other side (constant or parameter) through the mapping.

### M-2 Include fails for collection shapes the model accepts
- **Severity:** medium. **Status:** reproduced.
- **Repro:** navigation typed `IEnumerable<T>` or `IReadOnlyList<T>` initialised with `[]` → `NotSupportedException: Collection was of a fixed size`; `Collection<T>?`/`ObservableCollection<T>?` left null → `InvalidCastException` (a `List<T>` is assigned); `IReadOnlyCollection<T> Kids => _kids.AsReadOnly()` → "Collection is read-only"; `T[]` → "collections of type 'Kid[]' are not supported". `List<T>`, `ICollection<T> = new List<T>()`, `HashSet<T>` work.
- **Where:** `src/Rarugitu.EfMicro/Query/Execution/ShaperRuntime.cs:140-163`, `:423-433`. `Internal/NavigationCollections.Populate` and `GeneratedPropertyAccessor.Collection` (`src/Rarugitu.EfMicro/Internal/GeneratedCodeRegistry.cs:246`) handle these shapes but have no callers.
- **Expected:** wire the generated collection factory into Include fix-up; for a non-mutable existing instance replace it (settable property or backing field) or fail at model validation.

### M-3 Computed get-only properties make the model invalid
- **Severity:** medium. **Status:** reproduced.
- **Repro:** `public string FullName => First + " " + Last;` → "No usable constructor was found for 'Person' … must be bound to constructor parameters: FullName."
- **Where:** `src/Rarugitu.EfMicro/Metadata/Building/TypeBase.cs:112-131`, `ModelFinalizer.cs:971-976`.
- **Expected:** ignore get-only properties without a backing field or matching constructor parameter (EF Core convention); generator and reflection paths must agree.

### M-4 Private setters / get-only auto-properties on a base class
- **Severity:** medium-high (common DDD layout). **Status:** reproduced.
- **Repro:** `abstract class EntityBase<TKey> { public TKey Id { get; private set; } }`, `class Invoice : EntityBase<int>` in the context's own project → "No usable constructor…: Id". Also fails for a non-generic base class in a referenced assembly. Works for a non-generic base in the same project.
- **Where:** `src/Rarugitu.EfMicro/Metadata/Building/TypeBase.cs:112-141` reflects through the derived type (private base members invisible: use `DeclaringType`); `src/Rarugitu.EfMicro.Generator/ModelExtractor.cs:319-323` (cross-assembly members left to the fallback), `:521-537` (generic declaring types rejected).
- **Related (sub-review):** an override that redeclares only the getter is valid with the generator and invalid without; a private `MicroSet<T>` on a base context is mapped with the generator and ignored without.
- **Docs:** MAP-6.

### M-5 Class-level `[NotMapped]` is ignored
- **Severity:** medium. **Status:** reproduced. **Where:** `TypeBase.cs:123`. PRD MAP-2.

### M-6 Namespaces starting with "System" lose navigations
- **Severity:** medium-low. **Status:** reproduced (`namespace SystemsDomain`).
- **Where:** `ModelFinalizer.cs:192` (`StartsWith("System")`). **Expected:** exact `System` or `System.` prefix, as the generator does.

### M-7 Recursive complex type never terminates
- **Severity:** medium. **Status:** reproduced (`[ComplexType] class Node { string A; Node? Child; }` → OutOfMemory).
- **Where:** `ModelFinalizer.cs:95-97`. **Expected:** cycle detection and a validation error.

### M-8 bool ↔ string converter reads unknown text as false
- **Severity:** medium. **Status:** reproduced (`'1'`, `'yes'`, `'Y'` → `false`; writes `"true"`/`"false"`).
- **Where:** `src/Rarugitu.EfMicro/Metadata/BuiltInConverters.cs:35-37`, `Conventions/RuntimeConverters.cs:103`.
- **Expected:** throw on unknown values. Check what EF Core's `HasConversion<string>()` stores for `bool` and decide on compatibility.

### M-9 Self-referencing relationship not paired by convention
- **Severity:** medium. **Status:** reproduced.
- **Repro:** `Employee { int? ManagerId; Employee? Manager; List<Employee> Reports }` → "ambiguous inverse" plus a misleading "add 'EmployeeId'" error.
- **Where:** `ModelFinalizer.cs:314-329`. Also (sub-review): `[InverseProperty]` on one side only is reported as ambiguous; a one-to-many whose only FK candidate is the PK tells the user to add an existing property.

### M-10 Members of an optional struct complex type are not queryable
- **Severity:** low-medium. **Status:** reproduced.
- **Repro:** `Size? Opt`: `b.Opt.HasValue`, `b.Opt.Value.W` → "'Box.Opt#Size.Value' is not a mapped property". `b.Opt != null` works.

### M-11 Constructor parameter `int` bound to an `int?` property
- **Severity:** low-medium. **Status:** reproduced (bare `NullReferenceException` for a NULL row with generated code; sub-review: silently `0` with reflection).
- **Where:** `ModelFinalizer.cs:995-996`. **Expected:** validation error or a clear materialization error.

### M-12 Smaller model issues
- **Status:** sub-review unless noted.
  - NULL into a non-nullable `string` materializes as null silently (reproduced).
  - Conversion/overflow/enum-parse errors carry no column or property name; enum-from-string parsing is case-sensitive.
  - `(Flags & X) != 0` on text-stored flags reaches the database (42883); `SetProperty(c => c.Active, c => !c.Active)` with a bool→int converter fails 42804.
  - Facets and names are not validated: `HasMaxLength(-5)`, `HasPrecision(50,60)`, `ToTable("")`, `IsRequired(false)` on `int`.
  - An optional complex type with only nullable members reads back as null after storing an empty instance.
  - The duplicate-column check is case-insensitive (false positive for `id`/`ID` on PostgreSQL).
  - An abstract set type passes validation and fails at materialization.
  - BCL `[ComplexType]` cannot be applied to structs, against VAL-1's wording.
  - The materializer's catch-all retry (`src/Rarugitu.EfMicro/Query/Execution/EntityMaterializer.cs:47-67`) can run constructors and setters twice (code-reading): narrow the catch to the expected cast exceptions.

---

## G: generator, analyzers, NativeAOT

### G-1 The generator breaks the build for valid code
- **Severity:** high. **Status:** reproduced.
  - `file class Note {…}` / `file sealed class NotesDb …` → `CS0400` in `EfMicro.Context.NotesDb_*.g.cs`.
  - `[NotMapped, Obsolete("Use Name", error: true)] public string Title {…}` → `CS0619` in `EfMicro.Entity.Product_*.g.cs`.
  - `[Experimental("APP001")] public string? Beta { get; set; }` → `error APP001` in generated code.
- **Where:** `src/Rarugitu.EfMicro.Generator/ModelExtractor.cs:16-38` (no file-local check); `src/Rarugitu.EfMicro.Generator/SourceEmitter.cs:18-19` (disables only CS0612/CS0618; accessors emitted for `[NotMapped]` members).
- **Expected:** skip file-local types (reflection fallback, with a diagnostic); do not emit accessors for unmapped members; for obsolete-as-error or experimental members fall back to reflection accessors or suppress the specific diagnostic ID in the generated file.
- **Also (sub-review):** hint names embed the full type name; with `EmitCompilerGeneratedFiles` a very long name fails with CS0016. Hash or truncate.

### G-2 NativeAOT: collection projections of value types outside a hard-coded list throw
- **Severity:** high. **Status:** sub-review ran the AOT binary; code path confirmed.
- **Repro:** `db.Customers.Select(c => new Row<Status>(c.Name, c.Orders.Select(o => o.Status).ToList()))` in a NativeAOT build → `NotSupportedException: 'CollectionFactory.Make[Status](System.Boolean)' is missing native code`. Also `short`, `long?`, `DateOnly`, `DateTimeOffset`, `Guid?`, enums. JIT is fine. No publish warning.
- **Where:** `src/Rarugitu.EfMicro/Query/Execution/ShaperRuntime.cs:437-493` (nine hard-coded types, then `MakeGenericMethod` with IL3050 suppressed on an incorrect justification); called from `src/Rarugitu.EfMicro/Query/Translation/PlanCompiler.cs:340`.
- **Expected:** a non-generic path for value-type elements (for example build `List<T>` through a statically rooted factory captured from the query's expression tree, or box into `List<object>` and convert through a generated/rooted helper). Remove the suppression.
- **Done when:** the AOT sample projects collections of an enum, `short`, `long?` and `DateOnly`, and CI runs it.

### G-3 `[DynamicDependency]` for private nested entities raises IL2036
- **Severity:** high with warnings as errors. **Status:** sub-review.
- **Symptom:** `ILC : warning IL2036: …Preserve(): Unresolved type 'NestedDb+Secret' in 'DynamicDependencyAttribute'`; the stub preserves nothing.
- **Where:** `src/Rarugitu.EfMicro.Generator/SymbolHelpers.cs:25-39` builds the `+` name; `SourceEmitter.cs:41-52` emits it. The sub-review found ILC accepts `"Outer.Inner"`; verify and prefer the `typeof`-based `DynamicDependency(DynamicallyAccessedMemberTypes, Type)` overload where accessible.

### G-4 Hand-applied configurations are recognised only as a literal `ApplyConfiguration(new X())`
- **Severity:** medium. **Status:** reproduced (variable → `Configure` runs twice); other forms sub-review (factory method, extension method, field, direct `Configure` call, literal form in a base context's `OnModelCreating`).
- **Where:** `src/Rarugitu.EfMicro.Generator/ModelExtractor.cs:134-169`.
- **Expected:** make double application impossible at run time (track applied configuration types in `ModelBuilder` and skip repeats) instead of syntax matching. Document the order when several classes configure one entity (currently ordinal by full name, last wins).
- **Related:** S-2.

### G-5 `AsSingleQuery()` does not silence the runtime warning
- **Severity:** medium. **Status:** reproduced.
- **Where:** `src/Rarugitu.EfMicro/Query/Translation/PlanCompiler.cs:116` (`!_split && _includeCollections >= 2`). `docs/diagnostics.md:64` says it does.
- **Also:** the warning is logged on every execution (`src/Rarugitu.EfMicro/Query/Execution/QueryExecutor.cs:149-155`); log once per plan.

### G-6 Analyzer false positives
- **Severity:** medium. **Status:** sub-review.
  - EFM1001: key set in a generic base configuration, a generic extension on `EntityTypeBuilder<T>`, or a generic helper (`ModelAnalyzer.cs:96`, `:115-117`).
  - EFM1003: `[ConcurrencyCheck] DateTime` with fluent `ValueGeneratedOnAddOrUpdate()`; `[Timestamp] uint` or `[DatabaseGenerated(Computed)]` with fluent `IsConcurrencyToken()`; a property builder held in a variable (message reads "The concurrency token 'the property'…") (`ModelAnalyzer.cs:167-174`, `:206-212`, `:378-397`).
  - EFM1004: the same collection included twice with different lambda parameter names; `AsSplitQuery()` in another statement or applied by the caller (`QueryAnalyzer.cs:77-130`).
  - EFM1008: two one-to-many relationships in opposite directions configured with `HasMany().WithOne()` reported as many-to-many (`ModelAnalyzer.cs:258-305`).
  - EFM1007 stays after the class is applied by hand as its message instructs (`ConfigurationAnalyzer.cs:23-51`).
- **Where:** `src/Rarugitu.EfMicro.Generator/Analyzers/`.
- **Expected:** bail out when Fluent configuration cannot be followed, as `docs/diagnostics.md:3` promises.

### G-7 Entities from other assemblies silently use reflection
- **Severity:** low-medium. **Status:** reproduced.
- **Symptom:** an entity with private setters/constructor in a project without the generator gets an empty generated member list; accessors are `ReflectionPropertyAccessor`; constructors `null`. Works under JIT; trimming/AOT behavior of this layout was only partly tested.
- **Expected:** a build diagnostic (info) naming the type and suggesting referencing the package in the domain project; document in README.

### G-8 Packaging and build hygiene
- **Status:** sub-review, low.
  - `AnalyzerReleases.Shipped.md` is empty although packages are published.
  - Generator assembly version `0.0.0.0`; `GeneratedCode(…, "1.0.0")` stamp.
  - The shipped core DLL keeps `InternalsVisibleTo` for test assemblies.
  - `EnablePackageValidation` has no baseline.
  - The packed README links `[MIT](LICENSE)` relatively.

---

## A: API, infrastructure, diagnostics

### A-1 Non-generic `MicroContextOptions` is registered first-wins and never validated
- **Severity:** medium. **Status:** reproduced.
- **Repro:** register `FirstDb` (PostgreSQL) and `SecondDb` (SQL Server); `SecondDb`'s constructor takes non-generic `MicroContextOptions` → it runs with `FirstDb`'s options and emits PostgreSQL SQL.
- **Where:** `src/Rarugitu.EfMicro/MicroServiceCollectionExtensions.cs:80` (`TryAdd`); `src/Rarugitu.EfMicro/MicroContext.cs:36` (constructor never checks `options.ContextType`).
- **Expected:** throw in the `MicroContext` constructor when `options.ContextType` is set and not assignable from the context's type (EF Core's behavior).

### A-2 Plan and shape caches stop at 10,000 entries
- **Severity:** medium. **Status:** reproduced.
- **Symptom:** after 10,000 shapes every new shape is compiled on each execution (measured 1.4× entity query, 2.0× projection, 1.4× Include per round trip); no log; no eviction. Dynamic `Expression.Constant` values and dynamic `TagWith` text each create shapes (5 tags → 5 plans).
- **Where:** `src/Rarugitu.EfMicro/Query/QueryPipeline.cs:260`, `:277`; `src/Rarugitu.EfMicro/Query/QueryShapeCache.cs:25`, `:131`.
- **Expected:** eviction (LRU or clock), a one-time warning when the cap is hit, a metric for cache size and misses; keep the tag out of the shape key or cap its effect. S-5 removes the main growth vector.

### A-3 `IMicroCommandInterceptor` fires only for entity writes
- **Severity:** medium. **Status:** reproduced (fires for `InsertAsync`, `UpdateAsync`, `DeleteAsync`, `InsertRangeAsync`; not for queries, `FindAsync`, `ExecuteUpdateAsync`, `ExecuteDeleteAsync`).
- **Where:** `CommandScope.StartAsync` is called only at `src/Rarugitu.EfMicro/Update/UpdatePipeline.cs:137` and `:491`.
- **Expected:** call it from `QueryExecutor` for every command, or rename/document it as a write interceptor (XML docs, DIA-4).

### A-4 PostgreSQL package depends on Npgsql 11
- **Severity:** medium. **Status:** reproduced (nuspec; NU1605 when pinning `Microsoft.Extensions.Logging.Abstractions` 10.0.x).
- **Symptom:** `Rarugitu.EfMicro.PostgreSql` 10.x → `Npgsql 11.0.0` → `Microsoft.Extensions.*.Abstractions` 11.x in .NET 10 apps; next to `Npgsql.EntityFrameworkCore.PostgreSQL 10.x` the app silently gets Npgsql 11. Sub-review: SqlServer package pins `Microsoft.Data.SqlClient 8.0.0`, which next to EF Core SqlServer 10 changes the SqlClient version in the output.
- **Decision needed:** depend on the Npgsql major matching the .NET major (`[10.0.x, 12)` range) and the SqlClient major EF Core 10 uses, or document.

### A-5 Diagnostics timing and content
- **Severity:** low. **Status:** reproduced.
  - "Executed DbCommand", the span and `db.client.operation.duration` are emitted after enumeration ends and include consumer time (309 ms logged with a 300 ms consumer delay); an in-flight streamed query is invisible. Record execution time at first read and total time separately.
  - The provider's span is a sibling, not a child, for queries and `ExecuteUpdateAsync`; query spans have no `db.collection.name`.
  - SQL Server `error.type` falls back to the exception type name (code-reading).
  - Non-generic `IQueryProvider.CreateQuery/Execute` throw `NotSupportedException` (by design; document).
  - A captured `IQueryable` from another context instance runs on the executing context without error (EF Core throws): validate or document.
  - `IgnoreQueryFilters()` inside a subquery or one `Concat` operand disables filters for the whole query: document prominently (tenant filters).
  - No `AsNoTracking()` no-op, no non-generic `Entity(Type)`, no schema-only builder APIs, no `DbDataSource` overload for SQL Server (PRD CTX-5 wording), `AddMicroContextFactory` does not register the context: decide per item, document in a migration guide.

---

## R: release pipeline

### R-1 The `nuget` environment has no protection
- **Severity:** high (process). **Status:** settings confirmed through the GitHub API (`protection_rules: []`, `deployment_branch_policy: null`); the nuget.org side is unverified.
- **Symptom:** `ci.yml` runs on pushes to every branch; the only gate is the `if:` at `.github/workflows/ci.yml:140`. A branch that edits the workflow gets the `nuget` environment and `id-token: write`, bypassing the `main` ruleset.
- **Fix (repository settings, needs an admin; not a code change):** restrict the `nuget` environment's deployment branches and tags to `main` and `v*`; add required reviewers. Then update `docs/RELEASING.md` ("One-time setup") to list this as required, not optional.

### R-2 CI rough edges
- **Status:** sub-review, low.
  - Actions pinned by mutable tags, including `NuGet/login@v1` in the job holding `id-token: write`: pin by commit SHA.
  - A newer queued `main` run replaces an older queued one, so not every `main` commit gets a prerelease.
  - Forks get a failing `publish` job: add `github.repository == 'rarugitu/ef-micro'` to the `if:`.
  - CI always compiles with the SDK 11 compiler.
  - MinVer honoured an upper-case `V10.2.0` tag, which the `v*` tag ruleset does not protect.
  - The NativeAOT sample runs only against PostgreSQL; README claims SQL Server AOT was tested.

---

## D: documentation fixes

Apply after the code decisions above; each row is either "fix the doc" or resolved by the linked task.

| ID | File | Problem | Action |
|---|---|---|---|
| D-1 | `docs/PRD.md:211` | `IgnoreQueryFilters("SoftDelete")` does not compile | Use `IgnoreQueryFilters(["SoftDelete"])` or add a `params string[]` overload |
| D-2 | `docs/PRD.md:219` | `BeginTransactionAsync(ct)` does not compile | Add a `(CancellationToken)` overload (EF Core has one) or fix the sample |
| D-3 | `docs/PRD.md:130`, `:172` | Walkthrough uses `[Timestamp] byte[]` with a `UseNpgsql` comment | Note the PostgreSQL `uint`/`xmin` form |
| D-4 | PRD FLT-3 | Per-instance filter values | Resolved by S-1 |
| D-5 | PRD Security `:393`, `docs/ARCHITECTURE.md:192` | "Values are always sent as parameters" | Resolved by S-5 or reword |
| D-6 | `docs/PRD.md:436` | String-enum ordering rejected | Resolved by Q-7 |
| D-7 | PRD REL-1, REL-2 | Explicit FK; INNER when required | S-4, Q-8 |
| D-8 | PRD WRT-2, `docs/ARCHITECTURE.md:135` | Atomic range insert; transaction stays usable | W-1, W-2 |
| D-9 | PRD MAP-2, MAP-6, MAP-8, MAP-9 | Overclaims | M-5, M-4, W-10, M-1, S-3 |
| D-10 | PRD DIA-4, interceptor XML docs | Scope of the interceptor | A-3 |
| D-11 | `docs/ARCHITECTURE.md:178` | `ILIKE`, `NpgsqlBatch` | Remove: batches are `;`-separated statements in one command |
| D-12 | `docs/ARCHITECTURE.md:185`, `src/Rarugitu.EfMicro/Update/PartialUpdateSelector.cs:8` | Tuple selector `e => (e.A, e.B)` | C# rejects tuple literals in expression trees (CS8143): remove |
| D-13 | `docs/ARCHITECTURE.md:217`, `:233` | Collection shapes via `NavigationCollections.Populate` | M-2 |
| D-14 | ARCHITECTURE §2 | `Microsoft.Extensions` 10.0.x | A-4 |
| D-15 | ARCHITECTURE §7 | Provider errors wrapped | W-8 |
| D-16 | `docs/diagnostics.md:3`, `:64`, `:84` | Analyzer guarantees; `AsSingleQuery()`; config classes applied once | G-6, G-5, G-4, S-2 |
| D-17 | `README.md:72`, `docs/PRD.md:41`, `:407` | "No runtime reflection"; "materializers and parameter writers" | Reword: generated metadata, accessors and constructor factories; reflection fallback; projections compiled with `Expression.Compile` under JIT |
| D-18 | `README.md:78`, `:85`; PRD §9 | No AOT warnings; SQL Server AOT tested; "runs every V1 feature" | G-2, G-3, R-2 |
| D-19 | PRD QRY-4, FLT-6, `docs/PRD.md:419`, `src/Rarugitu.EfMicro.SqlServer/…/SqlServerTranslators.cs:10` | Refer to documents that do not exist | Write `docs/providers.md` (translated members per provider), a filter section in README (inserts are not filtered; `IgnoreQueryFilters` scope), and a migration guide |
| D-20 | `docs/RELEASING.md:50` | "Other branches never publish" | R-1 |
| D-21 | `docs/benchmarks.md:51`, `:136` | Sizes 507.0 + 39.5 KiB | Now 513.0 + 40.5 KiB; re-run benchmarks before 10.0.0 |
| D-22 | PRD §11 | Missing differences from EF Core | Add: explicit identity values ignored (W-11); `DateTime.Now/UtcNow` evaluated on the client; PostgreSQL `DateTime` is UTC-only `timestamptz`; config-class auto-apply (S-2); no savepoint per write (W-2); model built once from the first instance, no model-cache key; split queries not transactional; nested operations during streaming use extra connections; `UpdateAsync` never writes on-add generated columns |
| D-23 | New | PostgreSQL `DateTime` rules are undocumented | Document `Kind` handling; make the Unspecified-variable case throw EF Micro's message (today a raw Npgsql `InvalidCastException`) |

## Checked and fine (do not "fix")

- Concurrency: 48,000 mixed queries on 32 threads over shared and separate contexts gave no wrong results.
- LIKE escaping, identifier quoting, `TagWith` sanitisation (line breaks, `*/`), IN-list padding and the OPENJSON switch, null semantics (`col = @p OR (col IS NULL AND @p IS NULL)`), `ORDER BY (SELECT 1)` for Skip without ordering, `Take(0)`, split-query paging.
- Per-execution evaluation of `this.TenantId`, `DateTime.UtcNow` and static `AsyncLocal` values in queries and filters.
- Shape-cache correctness for captured queryables and null/non-null values; `FindAsync` is cached.
- Parameter masking in logs; provider error text hidden without sensitive logging; cancellation surfaces as `OperationCanceledException`.
- PostgreSQL date parts use `AT TIME ZONE 'UTC'` and are independent of the session time zone.
- Transaction/savepoint API, TX-3 guard release after errors and abandoned enumerations, user-connection state restore.
- Generator determinism, package layout, exact core-version pin, SourceLink, MinVer tag matrix.
