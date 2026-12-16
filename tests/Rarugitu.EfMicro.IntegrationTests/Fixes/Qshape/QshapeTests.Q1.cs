namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// Q-1: a join or SelectMany after Take, Skip, Distinct, GroupBy or a set operation applies to the result rows of those
// operators (the outer query is wrapped in a derived table first).
public abstract partial class QshapeTests
{
    [Fact]
    public async Task Q1_Join_after_Take()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.OrderBy(c => c.Id).Take(2)
            .Join(db.QsOrders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Id, OrderId = o.Id })
            .ToListAsync(Ct);

        var expected = Customers.OrderBy(c => c.Id).Take(2)
            .Join(Orders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Id, OrderId = o.Id });
        AssertSameRows(expected, actual);
        Assert.Equal(5, actual.Count);
    }

    [Fact]
    public async Task Q1_Join_after_Take_keeps_the_outer_order()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.OrderByDescending(c => c.Id).Skip(2).Take(2)
            .Join(db.QsOrders, c => c.Id, o => o.CustomerId, (c, o) => c.Id)
            .ToListAsync(Ct);

        Assert.Equal([3, 3, 2, 2], actual);
    }

    [Fact]
    public async Task Q1_Join_after_Skip()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.OrderBy(c => c.Id).Skip(1)
            .Join(db.QsOrders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Id, OrderId = o.Id })
            .ToListAsync(Ct);

        var expected = Customers.OrderBy(c => c.Id).Skip(1)
            .Join(Orders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Id, OrderId = o.Id });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_Join_after_Skip_and_Take()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.OrderBy(c => c.Id).Skip(1).Take(2)
            .Join(db.QsOrders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Name, o.Total })
            .ToListAsync(Ct);

        var expected = Customers.OrderBy(c => c.Id).Skip(1).Take(2)
            .Join(Orders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Name, o.Total });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_Join_after_Distinct()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsOrders.Select(o => o.CustomerId).Distinct()
            .Join(db.QsOrders, id => id, o => o.CustomerId, (id, o) => id)
            .ToListAsync(Ct);

        var expected = Orders.Select(o => o.CustomerId).Distinct()
            .Join(Orders, id => id, o => o.CustomerId, (id, o) => id);
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_Join_after_GroupBy()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.GroupBy(c => c.Tier).Select(g => new { g.Key, C = g.Count() })
            .Join(db.QsCustomers, x => x.Key, c => c.Tier, (x, c) => new { x.Key, x.C, c.Name })
            .ToListAsync(Ct);

        var expected = Customers.GroupBy(c => c.Tier).Select(g => new { g.Key, C = g.Count() })
            .Join(Customers, x => x.Key, c => c.Tier, (x, c) => new { x.Key, x.C, c.Name });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_Join_after_Union()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsOrders.Where(o => o.Id < 3).Select(o => o.CustomerId)
            .Union(db.QsOrders.Where(o => o.Id > 6).Select(o => o.CustomerId))
            .Join(db.QsOrders, id => id, o => o.CustomerId, (id, o) => new { id, o.Id })
            .ToListAsync(Ct);

        var expected = Orders.Where(o => o.Id < 3).Select(o => o.CustomerId)
            .Union(Orders.Where(o => o.Id > 6).Select(o => o.CustomerId))
            .Join(Orders, id => id, o => o.CustomerId, (id, o) => new { id, o.Id });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_LeftJoin_after_Take()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.OrderBy(c => c.Id).Skip(2).Take(2)
            .LeftJoin(db.QsOrders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Id, OrderId = (int?)o!.Id })
            .ToListAsync(Ct);

        var expected = Customers.OrderBy(c => c.Id).Skip(2).Take(2)
            .LeftJoin(Orders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Id, OrderId = o == null ? null : (int?)o.Id });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_RightJoin_after_Take()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.OrderBy(c => c.Id).Take(2)
            .RightJoin(db.QsOrders, c => c.Id, o => o.CustomerId, (c, o) => new { CustomerId = (int?)c!.Id, OrderId = o.Id })
            .ToListAsync(Ct);

        var expected = Customers.OrderBy(c => c.Id).Take(2)
            .RightJoin(Orders, c => c.Id, o => o.CustomerId, (c, o) => new { CustomerId = c == null ? null : (int?)c.Id, OrderId = o.Id });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_SelectMany_navigation_after_Take()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.OrderBy(c => c.Id).Take(2).SelectMany(c => c.Orders).Select(o => o.Id).ToListAsync(Ct);

        var expected = Customers.OrderBy(c => c.Id).Take(2).SelectMany(c => c.Orders).Select(o => o.Id);
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_SelectMany_with_result_selector_after_Take()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.OrderBy(c => c.Id).Take(2)
            .SelectMany(c => c.Orders, (c, o) => new { c.Name, o.Id })
            .ToListAsync(Ct);

        var expected = Customers.OrderBy(c => c.Id).Take(2).SelectMany(c => c.Orders, (c, o) => new { c.Name, o.Id });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_Query_syntax_from_from_after_Take()
    {
        await using var db = Fixture.Create();
        var actual = await (
            from c in db.QsCustomers.OrderBy(c => c.Id).Take(2)
            from o in db.QsOrders.Where(o => o.CustomerId == c.Id)
            select new { c.Id, OrderId = o.Id }).ToListAsync(Ct);

        var expected =
            from c in Customers.OrderBy(c => c.Id).Take(2)
            from o in Orders.Where(o => o.CustomerId == c.Id)
            select new { c.Id, OrderId = o.Id };
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_Cross_join_after_Take()
    {
        await using var db = Fixture.Create();
        var actual = await (
            from c in db.QsCustomers.OrderBy(c => c.Id).Take(2)
            from s in db.QsShippers
            select new { c.Id, ShipperId = s.Id }).ToListAsync(Ct);

        var expected =
            from c in Customers.OrderBy(c => c.Id).Take(2)
            from s in Shippers
            select new { c.Id, ShipperId = s.Id };
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_GroupJoin_DefaultIfEmpty_after_Take()
    {
        await using var db = Fixture.Create();
        var actual = await (
            from c in db.QsCustomers.OrderBy(c => c.Id).Skip(2).Take(2)
            join o in db.QsOrders on c.Id equals o.CustomerId into os
            from o in os.DefaultIfEmpty()
            select new { c.Id, OrderId = (int?)o!.Id }).ToListAsync(Ct);

        var expected =
            from c in Customers.OrderBy(c => c.Id).Skip(2).Take(2)
            join o in Orders on c.Id equals o.CustomerId into os
            from o in os.DefaultIfEmpty()
            select new { c.Id, OrderId = o == null ? null : (int?)o.Id };
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_SelectMany_after_Distinct()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsOrders.Select(o => o.CustomerId).Distinct()
            .SelectMany(id => db.QsOrders.Where(o => o.CustomerId == id), (id, o) => new { id, o.Id })
            .ToListAsync(Ct);

        var expected = Orders.Select(o => o.CustomerId).Distinct()
            .SelectMany(id => Orders.Where(o => o.CustomerId == id), (id, o) => new { id, o.Id });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_SelectMany_after_GroupBy()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.GroupBy(c => c.Tier).Select(g => new { g.Key, C = g.Count() })
            .SelectMany(x => db.QsCustomers.Where(c => c.Tier == x.Key), (x, c) => new { x.Key, x.C, c.Id })
            .ToListAsync(Ct);

        var expected = Customers.GroupBy(c => c.Tier).Select(g => new { g.Key, C = g.Count() })
            .SelectMany(x => Customers.Where(c => c.Tier == x.Key), (x, c) => new { x.Key, x.C, c.Id });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_SelectMany_DefaultIfEmpty_after_Take()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.OrderBy(c => c.Id).Skip(2).Take(2)
            .SelectMany(c => c.Orders.DefaultIfEmpty(), (c, o) => new { c.Id, Total = (decimal?)o!.Total })
            .ToListAsync(Ct);

        var expected = Customers.OrderBy(c => c.Id).Skip(2).Take(2)
            .SelectMany(c => c.Orders.DefaultIfEmpty(), (c, o) => new { c.Id, Total = o == null ? null : (decimal?)o.Total });
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_Join_after_Take_with_a_collection_projection()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.OrderBy(c => c.Id).Take(2)
            .Join(db.QsOrders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Id, OrderId = o.Id, Others = c.Orders.Select(x => x.Id).ToList() })
            .ToListAsync(Ct);

        var expected = Customers.OrderBy(c => c.Id).Take(2)
            .Join(Orders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Id, OrderId = o.Id, Others = c.Orders.Select(x => x.Id).ToList() });
        AssertSameRows(expected, actual.Select(x => new { x.Id, x.OrderId, Others = x.Others.Order().ToList() }));
    }

    [Fact]
    public async Task Q1_Select_after_Distinct_keeps_the_distinct_rows()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsOrders.Select(o => new { o.CustomerId, o.Id }).Distinct().Select(x => x.CustomerId).ToListAsync(Ct);

        var expected = Orders.Select(o => new { o.CustomerId, o.Id }).Distinct().Select(x => x.CustomerId);
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_Navigation_after_Distinct()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsOrders.Distinct().Select(o => o.Shipper!.Name).ToListAsync(Ct);

        var expected = Orders.Distinct().Select(o => o.Shipper == null ? null : o.Shipper.Name);
        AssertSameRows(expected, actual);
    }

    [Fact]
    public async Task Q1_Aggregate_after_Distinct_aggregates_the_distinct_rows()
    {
        await using var db = Fixture.Create();
        var sum = await db.QsOrders.Select(o => new { o.CustomerId, o.ShipperId }).Distinct().SumAsync(x => x.CustomerId, Ct);
        var average = await db.QsOrders.Select(o => new { o.CustomerId, o.ShipperId }).Distinct().AverageAsync(x => x.CustomerId, Ct);

        Assert.Equal(Orders.Select(o => new { o.CustomerId, o.ShipperId }).Distinct().Sum(x => x.CustomerId), sum);
        Assert.Equal(Orders.Select(o => new { o.CustomerId, o.ShipperId }).Distinct().Average(x => x.CustomerId), average, 10);
    }

    [Fact]
    public async Task Q1_Reference_navigation_after_Take_and_Union()
    {
        await using var db = Fixture.Create();
        var paged = await db.QsOrders.OrderBy(o => o.Id).Skip(1).Take(3).Select(o => new { o.Id, Name = (string?)o.Shipper!.Name }).ToListAsync(Ct);
        var union = await db.QsOrders.Where(o => o.Id < 3).Union(db.QsOrders.Where(o => o.Id > 5)).Select(o => new { o.Id, Name = (string?)o.Shipper!.Name }).ToListAsync(Ct);

        AssertSameRows(Orders.OrderBy(o => o.Id).Skip(1).Take(3).Select(o => new { o.Id, Name = o.Shipper == null ? null : o.Shipper.Name }), paged);
        AssertSameRows(Orders.Where(o => o.Id < 3).Union(Orders.Where(o => o.Id > 5)).Select(o => new { o.Id, Name = o.Shipper == null ? null : o.Shipper.Name }), union);
    }

    [Fact]
    public async Task Q1_SelectMany_after_Union()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsCustomers.Where(c => c.Id < 3).Union(db.QsCustomers.Where(c => c.Id > 3))
            .SelectMany(c => c.Orders, (c, o) => new { c.Name, o.Id })
            .ToListAsync(Ct);

        var expected = Customers.Where(c => c.Id < 3).Union(Customers.Where(c => c.Id > 3))
            .SelectMany(c => c.Orders, (c, o) => new { c.Name, o.Id });
        AssertSameRows(expected, actual);
    }
}
