namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexec;

/// <summary>
/// Q-14: <c>ToArray()</c> in collection projections. The elements are read into a list, which becomes the array once
/// the result's collections are complete (the QRY-8 deferral). Each result is compared with LINQ to Objects over the
/// same data, in single and split mode; a customer without orders gets an empty array.
/// </summary>
public abstract class ArrayProjectionTests(QexecFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IQueryable<QxCustomer> Memory => QxSeed.Customers.AsQueryable();

    public static TheoryData<bool> Modes => new() { false, true };

    private static IQueryable<T> Mode<T>(IQueryable<T> query, bool split)
        where T : class
        => split ? query.AsSplitQuery() : query.AsSingleQuery();

    private static string Text<T>(IEnumerable<T> items) => "[" + string.Join(",", items) + "]";

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Anonymous_types_with_arrays(bool split)
    {
        await using var db = fixture.Shop();

        var actual = await Mode(db.QxCustomers, split).OrderBy(c => c.Id)
            .Select(c => new
            {
                c.Id,
                Ids = c.Orders.Select(o => o.Id).ToArray(),
                Big = c.Orders.Where(o => o.Qty > 2).OrderByDescending(o => o.Qty).Select(o => o.Qty).ToArray(),
                Statuses = c.Orders.OrderBy(o => o.Id).Select(o => o.Status).ToArray(),
                Orders = c.Orders.ToArray(),
            })
            .ToListAsync(Ct);
        var expected = Memory.OrderBy(c => c.Id)
            .Select(c => new
            {
                c.Id,
                Ids = c.Orders.Select(o => o.Id).ToArray(),
                Big = c.Orders.Where(o => o.Qty > 2).OrderByDescending(o => o.Qty).Select(o => o.Qty).ToArray(),
                Statuses = c.Orders.OrderBy(o => o.Id).Select(o => o.Status).ToArray(),
                Orders = c.Orders.ToArray(),
            })
            .ToList();

        Assert.Equal(
            expected.Select(e => (e.Id, Text(e.Ids.Order()), Text(e.Big), Text(e.Statuses), Text(e.Orders.Select(o => o.Id).Order()))),
            actual.Select(a => (a.Id, Text(a.Ids.Order()), Text(a.Big), Text(a.Statuses), Text(a.Orders.Select(o => o.Id).Order()))));
        Assert.Empty(actual.Single(a => a.Id == 4).Ids);
        Assert.IsType<QxStatus[]>(actual[0].Statuses);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Dtos_records_and_constructors_with_arrays(bool split)
    {
        await using var db = fixture.Shop();
        var query = Mode(db.QxCustomers, split).OrderBy(c => c.Id);

        var settable = await query.Select(c => new QxArraySettableDto { Id = c.Id, Qtys = c.Orders.OrderBy(o => o.Id).Select(o => o.Qty).ToArray() }).ToListAsync(Ct);
        var init = await query.Select(c => new QxArrayInitDto { Id = c.Id, Skus = c.Orders.SelectMany(o => o.Lines).OrderBy(l => l.Id).Select(l => l.Sku).ToArray() }).ToListAsync(Ct);
        var record = await query.Select(c => new QxArrayRecord(c.Id, c.Orders.OrderBy(o => o.Id).Select(o => o.Qty).ToArray())).ToListAsync(Ct);
        var constructed = await query.Select(c => new QxArrayCountDto(c.Id, c.Orders.Select(o => o.Qty).ToArray())).ToListAsync(Ct);

        var customers = QxSeed.Customers.OrderBy(c => c.Id).ToList();
        Assert.Equal(customers.Select(c => c.Id + Text(c.Orders.OrderBy(o => o.Id).Select(o => o.Qty))), settable.Select(d => d.Id + Text(d.Qtys)));
        Assert.Equal(customers.Select(c => c.Id + Text(c.Orders.SelectMany(o => o.Lines).OrderBy(l => l.Id).Select(l => l.Sku))), init.Select(d => d.Id + Text(d.Skus)));
        Assert.Equal(customers.Select(c => c.Id + Text(c.Orders.OrderBy(o => o.Id).Select(o => o.Qty))), record.Select(d => d.Id + Text(d.Qtys)));
        Assert.Equal(customers.Select(c => (c.Id, c.Orders.Count, c.Orders.Sum(o => o.Qty))), constructed.Select(d => (d.Id, d.Count, d.Total)));
        Assert.NotNull(settable.Single(d => d.Id == 4).Qtys);
        Assert.Empty(record.Single(d => d.Id == 4).Qtys);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Nested_arrays_and_an_array_as_the_result(bool split)
    {
        await using var db = fixture.Shop();

        var nested = await Mode(db.QxCustomers, split).OrderBy(c => c.Id)
            .Select(c => new { c.Id, Orders = c.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Skus = o.Lines.OrderBy(l => l.Id).Select(l => l.Sku).ToArray() }).ToArray() })
            .ToListAsync(Ct);
        var jagged = await Mode(db.QxCustomers, split).OrderBy(c => c.Id)
            .Select(c => c.Orders.OrderBy(o => o.Id).Select(o => o.Lines.OrderBy(l => l.Id).Select(l => l.Qty).ToArray()).ToArray())
            .ToListAsync(Ct);
        var first = await Mode(db.QxCustomers, split).Where(c => c.Id == 3).Select(c => c.Orders.OrderBy(o => o.Id).Select(o => o.Id).ToArray()).FirstAsync(Ct);

        var customers = QxSeed.Customers.OrderBy(c => c.Id).ToList();
        Assert.Equal(
            customers.Select(c => c.Id + Text(c.Orders.OrderBy(o => o.Id).Select(o => o.Id + Text(o.Lines.OrderBy(l => l.Id).Select(l => l.Sku))))),
            nested.Select(c => c.Id + Text(c.Orders.Select(o => o.Id + Text(o.Skus)))));
        Assert.Equal(
            customers.Select(c => Text(c.Orders.OrderBy(o => o.Id).Select(o => Text(o.Lines.OrderBy(l => l.Id).Select(l => l.Qty))))),
            jagged.Select(c => Text(c.Select(Text))));
        Assert.Equal([300, 301, 302], first);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Streaming_results_with_arrays(bool split)
    {
        await using var db = fixture.Shop();
        var rows = new List<string>();

        await foreach (var row in Mode(db.QxCustomers, split).OrderBy(c => c.Id).Select(c => new { c.Id, Ids = c.Orders.Select(o => o.Id).ToArray() }).AsAsyncEnumerable().WithCancellation(Ct))
        {
            rows.Add(row.Id + Text(row.Ids.Order()));
        }

        Assert.Equal(QxSeed.Customers.OrderBy(c => c.Id).Select(c => c.Id + Text(c.Orders.Select(o => o.Id).Order())), rows);
    }
}

public sealed class QxArraySettableDto
{
    public int Id { get; set; }

    public int[] Qtys { get; set; } = null!;
}

public sealed class QxArrayInitDto
{
    public int Id { get; init; }

    public required string[] Skus { get; init; }
}

public sealed record QxArrayRecord(int Id, int[] Qtys);

public sealed class QxArrayCountDto(int id, int[] quantities)
{
    public int Id { get; } = id;

    public int Count { get; } = quantities.Length;

    public int Total { get; } = quantities.Sum();
}

[Collection(PostgreSqlQexecCollection.Name)]
public sealed class PostgreSqlArrayProjectionTests(PostgreSqlQexecFixture fixture) : ArrayProjectionTests(fixture);

[Collection(SqlServerQexecCollection.Name)]
public sealed class SqlServerArrayProjectionTests(SqlServerQexecFixture fixture) : ArrayProjectionTests(fixture);
