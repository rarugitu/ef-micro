namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// Q-3: NULL is a valid part of the identifier of Distinct, GroupBy and set-operation rows (and of rows from the
// optional side of a left join); "no child row" is detected with a marker instead, in single and split mode.
public abstract partial class QshapeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Child_Distinct_keeps_null(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Select(c => new { c.Id, L = c.Orders.Select(o => o.ShipperId).Distinct().ToList() }), split).ToListAsync(Ct);

        var expected = Customers.Select(c => new { c.Id, L = c.Orders.Select(o => o.ShipperId).Distinct().ToList() });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Child_GroupBy_keeps_the_null_group(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Select(c => new
        {
            c.Id,
            G = c.Orders.GroupBy(o => o.ShipperId).Select(g => new { g.Key, N = g.Count(), T = g.Sum(o => o.Total) }).ToList(),
        }), split).ToListAsync(Ct);

        var expected = Customers.Select(c => new
        {
            c.Id,
            G = c.Orders.GroupBy(o => o.ShipperId).Select(g => new { g.Key, N = g.Count(), T = g.Sum(o => o.Total) }).ToList(),
        });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Child_Union_keeps_null(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Select(c => new
        {
            c.Id,
            U = c.Orders.Where(o => o.Total < 35).Select(o => o.ShipperId).Union(c.Orders.Where(o => o.Total > 45).Select(o => o.ShipperId)).ToList(),
        }), split).ToListAsync(Ct);

        var expected = Customers.Select(c => new
        {
            c.Id,
            U = c.Orders.Where(o => o.Total < 35).Select(o => o.ShipperId).Union(c.Orders.Where(o => o.Total > 45).Select(o => o.ShipperId)).ToList(),
        });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Child_left_join_keeps_rows_without_a_match(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Select(c => new
        {
            c.Id,
            L = db.QsShippers.SelectMany(
                s => db.QsOrders.Where(o => o.ShipperId == s.Id && o.CustomerId == c.Id).DefaultIfEmpty(),
                (s, o) => new { s.Id, OrderId = (int?)o!.Id }).ToList(),
        }), split).ToListAsync(Ct);

        var expected = Customers.Select(c => new
        {
            c.Id,
            L = Shippers.SelectMany(
                s => Orders.Where(o => o.ShipperId == s.Id && o.CustomerId == c.Id).DefaultIfEmpty(),
                (s, o) => new { s.Id, OrderId = o == null ? null : (int?)o.Id }).ToList(),
        });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Root_Distinct_with_a_null_value_and_a_collection(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsOrders.Select(o => new { o.ShipperId }).Distinct()
            .Select(x => new { x.ShipperId, Ids = db.QsOrders.Where(o => o.ShipperId == x.ShipperId).Select(o => o.Id).ToList() }), split)
            .ToListAsync(Ct);

        var expected = Orders.Select(o => new { o.ShipperId }).Distinct()
            .Select(x => new { x.ShipperId, Ids = Orders.Where(o => o.ShipperId == x.ShipperId).Select(o => o.Id).ToList() });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Root_GroupBy_with_a_null_key_and_a_collection(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsOrders.GroupBy(o => o.ShipperId).Select(g => new { g.Key, N = g.Count() })
            .Select(x => new { x.Key, x.N, Ids = db.QsOrders.Where(o => o.ShipperId == x.Key).Select(o => o.Id).ToList() }), split)
            .ToListAsync(Ct);

        var expected = Orders.GroupBy(o => o.ShipperId).Select(g => new { g.Key, N = g.Count() })
            .Select(x => new { x.Key, x.N, Ids = Orders.Where(o => o.ShipperId == x.Key).Select(o => o.Id).ToList() });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Root_Union_with_a_null_value_and_a_collection(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsOrders.Where(o => o.Id < 4).Select(o => new { o.ShipperId })
            .Union(db.QsOrders.Where(o => o.Id > 5).Select(o => new { o.ShipperId }))
            .Select(x => new { x.ShipperId, Ids = db.QsOrders.Where(o => o.ShipperId == x.ShipperId).Select(o => o.Id).ToList() }), split)
            .ToListAsync(Ct);

        var expected = Orders.Where(o => o.Id < 4).Select(o => new { o.ShipperId })
            .Union(Orders.Where(o => o.Id > 5).Select(o => new { o.ShipperId }))
            .Select(x => new { x.ShipperId, Ids = Orders.Where(o => o.ShipperId == x.ShipperId).Select(o => o.Id).ToList() });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Root_Include_after_Distinct_with_null_columns(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Include(c => c.Orders).Distinct(), split).ToListAsync(Ct);

        var expected = Customers.Select(c => new { c.Id, c.Email, Orders = c.Orders.Select(o => o.Id).ToList() });
        AssertSameRows(expected, actual.Select(c => new { c.Id, c.Email, Orders = c.Orders.Select(o => o.Id).ToList() }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Root_left_join_with_a_collection(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.SelectMany(
            c => c.Orders.Where(o => o.ShipperId == 1).DefaultIfEmpty(),
            (c, o) => new { c.Id, OrderId = (int?)o!.Id, Names = db.QsShippers.Where(s => s.Id <= c.Tier).Select(s => s.Name).ToList() }), split)
            .ToListAsync(Ct);

        var expected = Customers.SelectMany(
            c => c.Orders.Where(o => o.ShipperId == 1).DefaultIfEmpty(),
            (c, o) => new { c.Id, OrderId = o == null ? null : (int?)o.Id, Names = Shippers.Where(s => s.Id <= c.Tier).Select(s => s.Name).ToList() });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Nested_collections_with_null_identifiers(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Select(c => new
        {
            c.Id,
            G = c.Orders.Select(o => o.ShipperId).Distinct()
                .Select(id => new { id, Notes = db.QsOrders.Where(o => o.ShipperId == id).Select(o => o.Note).Distinct().ToList() })
                .ToList(),
        }), split).ToListAsync(Ct);

        var expected = Customers.Select(c => new
        {
            c.Id,
            G = c.Orders.Select(o => o.ShipperId).Distinct()
                .Select(id => new { id, Notes = Orders.Where(o => o.ShipperId == id).Select(o => o.Note).Distinct().ToList() })
                .ToList(),
        });
        AssertSameRows(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Q3_Child_left_join_on_a_plain_collection_keeps_rows_without_a_match(bool split)
    {
        await using var db = Fixture.Create();
        var actual = await Mode(db.QsCustomers.Select(c => new
        {
            c.Id,
            L = c.Orders.SelectMany(o => db.QsShippers.Where(s => s.Id == o.ShipperId).DefaultIfEmpty(), (o, s) => new { o.Id, S = (int?)s!.Id }).ToList(),
        }), split).ToListAsync(Ct);

        var expected = Customers.Select(c => new
        {
            c.Id,
            L = c.Orders.SelectMany(o => Shippers.Where(s => s.Id == o.ShipperId).DefaultIfEmpty(), (o, s) => new { o.Id, S = s == null ? null : (int?)s.Id }).ToList(),
        });
        AssertSameRows(expected, actual);
    }
}
