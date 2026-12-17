# Fix notes: qshape (Q-1, Q-3, Q-9, Q-10)

Notes for the docs agent. Each section: the behavior now, the doc change needed, and differences from EF Core.

## Q-1 Join / SelectMany after Take, Skip, Distinct, GroupBy or a set operation

**Behavior now.** `Join`, `LeftJoin`, `RightJoin`, `SelectMany` (navigation, correlated query, cross join, `DefaultIfEmpty`
left join, `GroupJoin` + `SelectMany`) apply to the result rows of the operators before them. When the outer query has
`LIMIT`/`OFFSET` (Take, Skip, ElementAt), `DISTINCT`, `GROUP BY`, or is a set operation (Union, Concat, Intersect,
Except), it is wrapped in a derived table (`FROM (SELECT ... LIMIT n) AS x JOIN ...`) before the join is added. The
outer ordering is kept outside the derived table. Results match LINQ to Objects.

Same root cause, also fixed: `Select` after `Distinct` used to replace the DISTINCT column list
(`Select(o => new { o.CustomerId, o.Id }).Distinct().Select(x => x.CustomerId)` returned each customer once). A
`Select` after `Distinct` now wraps the DISTINCT query in a derived table first, so it keeps the distinct rows; this
also covers reference navigations used after `Distinct` (`Distinct().Select(o => o.Shipper.Name)`).

**Docs.**
- PRD QRY-2/QRY-3 (operator list): no wording change needed if it already says operators compose in any order; if it
  lists restrictions on joins after paging/Distinct/GroupBy, remove them.
- ARCHITECTURE §6 (translation, pushdown): state the rule "an operator that would change the rows of a query that
  already has LIMIT/OFFSET, DISTINCT, GROUP BY or a set operation wraps it in a derived table first", and list joins,
  SelectMany and Select-after-Distinct with Where/OrderBy/Skip/Take/aggregates.

**EF Core.** Same results as EF Core (EF Core also pushes these down into subqueries). No PRD §11 entry.

## Q-3 NULL in Distinct / GroupBy / set-operation identifiers

**Behavior now.** NULL is a valid part of a result row's identifier. Identifiers of non-entity rows are the Distinct
columns, the GroupBy keys, the set-operation columns, and the keys of the optional side of a left join; all may be
NULL. Rows with NULL in those columns are now returned and their collections are filled, in single and split mode:
- `c.Orders.Select(o => o.ShipperId).Distinct().ToList()` contains `null`; the NULL-key group of a `GroupBy` and the
  NULL of a `Union` are kept; `DefaultIfEmpty` elements of a collection are kept.
- A root query whose identifier contains NULL (Distinct, GroupBy, Union, left join, `Include(...).Distinct()` over
  nullable columns) no longer throws "a result row has a NULL identifier" and its collections are no longer empty with
  `AsSplitQuery()`.

**How "no element" is detected (ARCHITECTURE §6 / shaping).** In a single query a collection is joined with LEFT JOIN
(or OUTER APPLY / LEFT JOIN LATERAL). A row without an element used to be recognised by a NULL element identifier;
now each collection projection has a marker: the joined table's key when the collection is a plain table join, or a
constant `1 AS m` projected by the derived table otherwise. A NULL marker means "no element". Split queries use inner
joins and need no marker. Identifier values are compared with NULL equal to NULL (as DISTINCT/GROUP BY/UNION do).

**Docs.** ARCHITECTURE §6 (collections / row identifiers): replace any statement that identifiers are keys that are
never NULL with the above. No PRD change (this is the documented LINQ behavior, QRY-3/QRY-8).

**EF Core.** Same results as LINQ to Objects. No PRD §11 entry.

## Q-9 GroupBy on a constant

**Behavior now.** `GroupBy` whose key is only constants or captured values (`GroupBy(o => 1)`, `GroupBy(o => key)`,
`GroupBy(o => true, ...)`) behaves like LINQ: no groups for no rows, one group otherwise. Before, no GROUP BY was
emitted, so an aggregate over no rows returned one row (`{ C = 0, S = 0 }`), `Max` threw the NULL-result error, and
`GroupBy(o => 1).Count()` counted rows instead of groups.

**How.** As EF Core does: a derived table projects the key's values as columns (`SELECT ..., 1 AS c FROM ...`) and the
query groups by those columns (`GROUP BY s.c`). A constant cannot be grouped by directly: SQL Server rejects it and
PostgreSQL reads an integer as a column position. `g.Key` is then read from that column (a key with no store type, e.g.
a captured anonymous object, stays a client value and the query groups by a constant `1` column).

**Docs.** ARCHITECTURE §6 (GroupBy translation): one sentence on constant keys. No PRD change.

**EF Core.** Same as EF Core. No PRD §11 entry.

## Q-10 Filtered Include with a navigation in the predicate

**Behavior now.** A filtered Include, or a collection projection, whose `Where` reads a reference navigation
(`Include(c => c.Orders.Where(o => o.Shipper.Name == "DHL"))`) produces valid SQL in single and split mode. The
collection's query is joined as a derived table (`OUTER APPLY` / `CROSS APPLY` on SQL Server, `LEFT JOIN LATERAL` /
`JOIN LATERAL ... ON TRUE` on PostgreSQL) that holds the navigation join and the filter. Before, the filter was moved
into the ON clause of the collection's table, ahead of the navigation's join (42P01 "missing FROM-clause entry").
Collections whose filter reads only their own table still use a plain LEFT JOIN. `ThenInclude` of the same navigation
works too.

Decision: derived/lateral table (the task allowed join reordering, a derived table, or an error); it is valid on both
providers and reuses the existing OUTER APPLY path.

**Docs.** PRD REL-3 (filtered Include): no restriction to document; if it lists one about navigations in the filter,
remove it.

**EF Core.** Same as EF Core. No PRD §11 entry.
