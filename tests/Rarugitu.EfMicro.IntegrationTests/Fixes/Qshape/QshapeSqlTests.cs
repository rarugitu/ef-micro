namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

/// <summary>SQL text checks of the query-structure fixes on both providers (no database needed).</summary>
public sealed partial class QshapeSqlTests
{
    private static IEnumerable<(QsDb Db, bool SqlServer)> Both() => [(QshapeSqlOnly.PostgreSql(), false), (QshapeSqlOnly.SqlServer(), true)];

    /// <summary>Asserts that <paramref name="keyword"/> is inside the derived table, which comes before the join.</summary>
    private static void AssertInsideDerivedTableBeforeJoin(string sql, string keyword, string join = "INNER JOIN")
    {
        var from = sql.IndexOf("FROM (", StringComparison.Ordinal);
        var joinIndex = sql.IndexOf(join, StringComparison.Ordinal);
        var keywordIndex = sql.IndexOf(keyword, StringComparison.Ordinal);
        Assert.True(from >= 0 && keywordIndex > from && joinIndex > keywordIndex, sql);
        Assert.True(sql.IndexOf(") AS ", keywordIndex, StringComparison.Ordinal) < joinIndex, sql);
    }

    [Fact]
    public void Q1_Join_after_Take_joins_the_paged_derived_table()
    {
        foreach (var (db, sqlServer) in Both())
        {
            using (db)
            {
                var sql = db.QsCustomers.OrderBy(c => c.Id).Take(2)
                    .Join(db.QsOrders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Id, OrderId = o.Id })
                    .ToQueryString();

                AssertInsideDerivedTableBeforeJoin(sql, sqlServer ? "TOP(" : "LIMIT");
            }
        }
    }

    [Fact]
    public void Q1_Join_after_Skip_Distinct_and_GroupBy_joins_a_derived_table()
    {
        foreach (var (db, sqlServer) in Both())
        {
            using (db)
            {
                AssertInsideDerivedTableBeforeJoin(
                    db.QsCustomers.OrderBy(c => c.Id).Skip(1).Join(db.QsOrders, c => c.Id, o => o.CustomerId, (c, o) => o.Id).ToQueryString(),
                    "OFFSET");
                AssertInsideDerivedTableBeforeJoin(
                    db.QsOrders.Select(o => o.CustomerId).Distinct().Join(db.QsOrders, id => id, o => o.CustomerId, (id, o) => id).ToQueryString(),
                    "SELECT DISTINCT");
                AssertInsideDerivedTableBeforeJoin(
                    db.QsCustomers.GroupBy(c => c.Tier).Select(g => new { g.Key, C = g.Count() })
                        .Join(db.QsCustomers, x => x.Key, c => c.Tier, (x, c) => new { x.Key, x.C, c.Name }).ToQueryString(),
                    "GROUP BY");
                AssertInsideDerivedTableBeforeJoin(
                    db.QsCustomers.OrderBy(c => c.Id).Take(2).SelectMany(c => c.Orders.DefaultIfEmpty(), (c, o) => new { c.Id, Total = (decimal?)o!.Total }).ToQueryString(),
                    sqlServer ? "TOP(" : "LIMIT",
                    "LEFT JOIN");
            }
        }
    }

    [Fact]
    public void Q1_Select_after_Distinct_keeps_the_distinct_columns()
    {
        foreach (var (db, _) in Both())
        {
            using (db)
            {
                var sql = db.QsOrders.Select(o => new { o.CustomerId, o.Id }).Distinct().Select(x => x.CustomerId).ToQueryString();

                Assert.Contains("SELECT DISTINCT", sql, StringComparison.Ordinal);
                Assert.Contains("\"Id\"", sql.Replace('[', '"').Replace(']', '"'), StringComparison.Ordinal);
                Assert.Contains("FROM (", sql, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Q3_Child_Distinct_and_GroupBy_project_a_marker_from_the_derived_table()
    {
        foreach (var (db, sqlServer) in Both())
        {
            using (db)
            {
                var distinct = db.QsCustomers.Select(c => new { c.Id, L = c.Orders.Select(o => o.ShipperId).Distinct().ToList() }).ToQueryString();
                var grouped = db.QsCustomers.Select(c => new { c.Id, G = c.Orders.GroupBy(o => o.ShipperId).Select(g => new { g.Key, N = g.Count() }).ToList() })
                    .ToQueryString();

                foreach (var sql in new[] { distinct, grouped })
                {
                    Assert.Contains(sqlServer ? "OUTER APPLY (" : "LEFT JOIN LATERAL (", sql, StringComparison.Ordinal);
                    Assert.Contains(sqlServer ? "1 AS [m]" : "1 AS \"m\"", sql, StringComparison.Ordinal);
                    Assert.Contains(sqlServer ? "[q1].[m]" : "\"q1\".\"m\"", sql, StringComparison.Ordinal);
                }

                // A plain navigation needs no marker: the joined table's key is NULL only when there is no row.
                var plain = db.QsCustomers.Select(c => new { c.Id, L = c.Orders.Select(o => o.Note).ToList() }).ToQueryString();
                Assert.DoesNotContain(" AS [m]", plain, StringComparison.Ordinal);
                Assert.DoesNotContain(" AS \"m\"", plain, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Q3_Split_queries_need_no_marker()
    {
        using var db = QshapeSqlOnly.SqlServer();
        var sql = db.QsCustomers.Select(c => new { c.Id, L = c.Orders.Select(o => o.ShipperId).Distinct().ToList() }).AsSplitQuery().ToQueryString();

        Assert.DoesNotContain(" AS [m]", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Q9_GroupBy_constant_groups_by_a_column_of_a_derived_table()
    {
        foreach (var (db, sqlServer) in Both())
        {
            using (db)
            {
                var key = "all";
                var constant = db.QsOrders.GroupBy(o => 1).Select(g => new { g.Key, C = g.Count() }).ToQueryString();
                var captured = db.QsOrders.GroupBy(o => key).Select(g => new { g.Key, C = g.Count() }).ToQueryString();

                Assert.Contains(sqlServer ? "1 AS [c]" : "1 AS \"c\"", constant, StringComparison.Ordinal);
                Assert.Contains(sqlServer ? "GROUP BY [q0].[c]" : "GROUP BY \"q0\".\"c\"", constant, StringComparison.Ordinal);
                Assert.Contains(sqlServer ? "@__key_0 AS [c]" : "@__key_0 AS \"c\"", captured, StringComparison.Ordinal);
                Assert.Contains(sqlServer ? "GROUP BY [q0].[c]" : "GROUP BY \"q0\".\"c\"", captured, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Q10_Filtered_Include_reading_a_navigation_joins_a_derived_table()
    {
        foreach (var (db, sqlServer) in Both())
        {
            using (db)
            {
                var single = db.QsCustomers.Include(c => c.Orders.Where(o => o.Shipper!.Name == "DHL")).ToQueryString();
                var split = db.QsCustomers.Include(c => c.Orders.Where(o => o.Shipper!.Name == "DHL")).AsSplitQuery().ToQueryString();

                foreach (var (sql, apply) in new[] { (single, sqlServer ? "OUTER APPLY (" : "LEFT JOIN LATERAL ("), (split, sqlServer ? "CROSS APPLY (" : "JOIN LATERAL (") })
                {
                    // The shippers join and the filter on it are both inside the derived table.
                    var start = sql.IndexOf(apply, StringComparison.Ordinal);
                    var shippers = sql.IndexOf(sqlServer ? "[QsShippers]" : "\"QsShippers\"", StringComparison.Ordinal);
                    var where = sql.IndexOf("WHERE", start, StringComparison.Ordinal);
                    var end = sql.IndexOf(") AS ", start, StringComparison.Ordinal);
                    Assert.True(start >= 0 && shippers > start && where > shippers && end > where, sql);
                }
            }
        }
    }

    [Fact]
    public void Aggregate_over_a_navigation_of_the_elements_does_not_group_by_its_table()
    {
        // The related table can have a column that can't be grouped by (json).
        foreach (var (db, sqlServer) in Both())
        {
            using (db)
            {
                var sql = db.QsOrders.GroupBy(o => o.Id).Select(g => new { g.Key, Name = g.Max(o => o.Customer.Name) }).ToQueryString();

                Assert.EndsWith(sqlServer ? "GROUP BY [q].[Id]" : "GROUP BY \"q\".\"Id\"", sql.TrimEnd());
            }
        }
    }
}
