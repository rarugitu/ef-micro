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
