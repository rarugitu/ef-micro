namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// Q-9: GroupBy on a constant (or a captured value) makes one group when there are rows and none when there are none.
public abstract partial class QshapeTests
{
    [Fact]
    public async Task Q9_GroupBy_constant_over_no_rows_returns_no_groups()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsOrders.Where(o => o.Id < 0).GroupBy(o => 1).Select(g => new { C = g.Count(), S = g.Sum(o => o.Total) }).ToListAsync(Ct);

        var expected = Orders.Where(o => o.Id < 0).GroupBy(o => 1).Select(g => new { C = g.Count(), S = g.Sum(o => o.Total) });
        AssertSameRows(expected, actual);
        Assert.Empty(actual);
    }

    [Fact]
    public async Task Q9_GroupBy_constant_Max_over_no_rows_does_not_throw()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsOrders.Where(o => o.Id < 0).GroupBy(o => 1).Select(g => g.Max(o => o.Total)).ToListAsync(Ct);

        Assert.Empty(actual);
    }

    [Fact]
    public async Task Q9_GroupBy_constant_makes_one_group()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsOrders.GroupBy(o => 1)
            .Select(g => new { g.Key, C = g.Count(), S = g.Sum(o => o.Total), M = g.Max(o => o.Total), A = g.Average(o => o.Total) })
            .ToListAsync(Ct);

        var expected = Orders.GroupBy(o => 1)
            .Select(g => new { g.Key, C = g.Count(), S = g.Sum(o => o.Total), M = g.Max(o => o.Total), A = g.Average(o => o.Total) });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q9_GroupBy_captured_value()
    {
        await using var db = Fixture.Create();
        var key = "all";
        var actual = await db.QsOrders.Where(o => o.ShipperId != null).GroupBy(o => key).Select(g => new { g.Key, C = g.Count() }).ToListAsync(Ct);
        var none = await db.QsOrders.Where(o => o.Id > 100).GroupBy(o => key).Select(g => new { g.Key, C = g.Count() }).ToListAsync(Ct);

        AssertSameRows(Orders.Where(o => o.ShipperId != null).GroupBy(o => key).Select(g => new { g.Key, C = g.Count() }), actual);
        Assert.Empty(none);
    }

    [Fact]
    public async Task Q9_GroupBy_constant_with_element_and_result_selectors()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsOrders.GroupBy(o => true, o => o.Total, (k, totals) => new { k, S = totals.Sum(), C = totals.Count() }).ToListAsync(Ct);

        AssertSameRows(Orders.GroupBy(o => true, o => o.Total, (k, totals) => new { k, S = totals.Sum(), C = totals.Count() }), actual);
    }

    [Fact]
    public async Task Q9_Count_of_constant_groups()
    {
        await using var db = Fixture.Create();
        var some = await db.QsOrders.GroupBy(o => 1).CountAsync(Ct);
        var none = await db.QsOrders.Where(o => o.Id < 0).GroupBy(o => 1).CountAsync(Ct);

        Assert.Equal(Orders.GroupBy(o => 1).Count(), some);
        Assert.Equal(0, none);
    }

    [Fact]
    public async Task Q9_GroupBy_constant_after_Take_and_before_a_join()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsOrders.OrderBy(o => o.Id).Take(3).GroupBy(o => 2).Select(g => new { g.Key, S = g.Sum(o => o.Total) })
            .Join(db.QsCustomers, x => x.Key, c => c.Id, (x, c) => new { x.Key, x.S, c.Name })
            .ToListAsync(Ct);

        var expected = Orders.OrderBy(o => o.Id).Take(3).GroupBy(o => 2).Select(g => new { g.Key, S = g.Sum(o => o.Total) })
            .Join(Customers, x => x.Key, c => c.Id, (x, c) => new { x.Key, x.S, c.Name });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q9_GroupBy_constant_in_a_collection_projection(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Select(c => new { c.Id, G = c.Orders.GroupBy(o => 0).Select(g => new { g.Key, N = g.Count() }).ToList() }), split)
            .ToListAsync(Ct);

        var expected = Customers.Select(c => new { c.Id, G = c.Orders.GroupBy(o => 0).Select(g => new { g.Key, N = g.Count() }).ToList() });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q9_GroupBy_constant_in_a_correlated_subquery()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.Select(c => new { c.Id, Groups = c.Orders.GroupBy(o => 1).Count(), Max = c.Orders.GroupBy(o => 1).Select(g => (decimal?)g.Max(o => o.Total)).FirstOrDefault() })
            .ToListAsync(Ct);

        var expected = Customers.Select(c => new { c.Id, Groups = c.Orders.GroupBy(o => 1).Count(), Max = c.Orders.GroupBy(o => 1).Select(g => (decimal?)g.Max(o => o.Total)).FirstOrDefault() });
        AssertSameRows(expected, actual);
    }
}
