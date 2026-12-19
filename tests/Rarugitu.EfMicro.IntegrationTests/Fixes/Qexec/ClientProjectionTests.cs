namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexec;

/// <summary>
/// Q-2: allowed client code in the final projection runs only after every row of a root, including its collections, was
/// read (QRY-8). Each result is compared with LINQ to Objects over the same data, in single and split mode, for sync, async,
/// streaming and single-result execution.
/// </summary>
public abstract class ClientProjectionTests(QexecFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IQueryable<QxCustomer> Memory => QxSeed.Customers.AsQueryable();

    public static TheoryData<bool> Modes => new() { false, true };

    private static int CountOrders(QxCustomer c) => c.Orders.Count;

    private static int Double(int value) => value * 2;

    private static string Join(IEnumerable<int> values) => string.Join(",", values);

    private static string JoinSkus(IEnumerable<string> values) => string.Concat(values);

    private static IQueryable<T> Mode<T>(IQueryable<T> query, bool split)
        where T : class
        => split ? query.AsSplitQuery() : query.AsSingleQuery();

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Client_method_over_an_included_collection(bool split)
    {
        await using var db = fixture.Shop();
        var actual = await Mode(db.QxCustomers.Include(c => c.Orders), split).AllowClientEvaluation().OrderBy(c => c.Id).Select(c => new { c.Id, N = CountOrders(c) }).ToListAsync(Ct);
        var expected = Memory.OrderBy(c => c.Id).Select(c => new { c.Id, N = CountOrders(c) }).ToList();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task String_join_over_a_collection_projection(bool split)
    {
        await using var db = fixture.Shop();
        var actual = await Mode(db.QxCustomers, split).AllowClientEvaluation().OrderBy(c => c.Id).Select(c => new { c.Id, S = string.Join(",", c.Orders.Select(o => o.Id)) }).ToListAsync(Ct);
        var expected = Memory.OrderBy(c => c.Id).Select(c => new { c.Id, S = string.Join(",", c.Orders.Select(o => o.Id)) }).ToList();
        Assert.Equal(expected, actual);
        Assert.Contains(actual, r => r.S.Length > 0);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Count_of_a_projected_list(bool split)
    {
        await using var db = fixture.Shop();
        var actual = await Mode(db.QxCustomers, split).OrderBy(c => c.Id).Select(c => new { c.Id, N = c.Orders.Select(o => o.Id).ToList().Count }).ToListAsync(Ct);
        var expected = Memory.OrderBy(c => c.Id).Select(c => new { c.Id, N = c.Orders.Select(o => o.Id).ToList().Count }).ToList();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Dto_constructor_reads_the_list(bool split)
    {
        await using var db = fixture.Shop();
        var actual = await Mode(db.QxCustomers, split).OrderBy(c => c.Id).Select(c => new QxCountingDto(c.Id, c.Orders.Select(o => o.Qty).ToList())).ToListAsync(Ct);
        var expected = Memory.OrderBy(c => c.Id).Select(c => new QxCountingDto(c.Id, c.Orders.Select(o => o.Qty).ToList())).ToList();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Client_aggregate_with_a_local_function(bool split)
    {
        await using var db = fixture.Shop();
        var actual = await Mode(db.QxCustomers, split).AllowClientEvaluation().Where(c => c.Orders.Any()).OrderBy(c => c.Id).Select(c => new { c.Id, M = c.Orders.Max(o => Double(o.Qty)) }).ToListAsync(Ct);
        var expected = Memory.Where(c => c.Orders.Any()).OrderBy(c => c.Id).Select(c => new { c.Id, M = c.Orders.Max(o => Double(o.Qty)) }).ToList();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Client_code_in_collection_elements_reads_their_nested_collections(bool split)
    {
        await using var db = fixture.Shop();
        var actual = await Mode(db.QxCustomers, split)
            .AllowClientEvaluation()
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, Orders = c.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Skus = JoinSkus(o.Lines.OrderBy(l => l.Id).Select(l => l.Sku)) }).ToList() })
            .ToListAsync(Ct);
        var expected = Memory
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, Orders = c.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Skus = JoinSkus(o.Lines.OrderBy(l => l.Id).Select(l => l.Sku)) }).ToList() })
            .ToList();
        Assert.Equal(Flatten(expected.Select(c => (c.Id, c.Orders.Select(o => $"{o.Id}={o.Skus}")))), Flatten(actual.Select(c => (c.Id, c.Orders.Select(o => $"{o.Id}={o.Skus}")))));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Client_code_over_two_collections_and_a_nested_one(bool split)
    {
        await using var db = fixture.Shop();
        var actual = await Mode(db.QxCustomers, split)
            .AllowClientEvaluation()
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, S = Join(c.Orders.Select(o => o.Lines.Count).ToList()) + "|" + Join(c.Notes.Select(n => n.Id).ToList()) })
            .ToListAsync(Ct);
        var expected = Memory
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, S = Join(c.Orders.Select(o => o.Lines.Count).ToList()) + "|" + Join(c.Notes.Select(n => n.Id).ToList()) })
            .ToList();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Synchronous_and_streaming_enumeration(bool split)
    {
        using var db = fixture.Shop();
        var query = Mode(db.QxCustomers.Include(c => c.Orders), split).AllowClientEvaluation().OrderBy(c => c.Id).Select(c => new { c.Id, N = CountOrders(c), S = Join(c.Orders.Select(o => o.Qty).ToList()) });
        var expected = Memory.OrderBy(c => c.Id).Select(c => new { c.Id, N = CountOrders(c), S = Join(c.Orders.Select(o => o.Qty).ToList()) }).ToList();

        Assert.Equal(expected, query.ToList());
        var streamed = new List<object>();
        foreach (var row in query)
        {
            streamed.Add(row);
        }

        Assert.Equal(expected.Cast<object>(), streamed);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Async_streaming(bool split)
    {
        await using var db = fixture.Shop();
        var query = Mode(db.QxCustomers, split).AllowClientEvaluation().OrderBy(c => c.Id).Select(c => new { c.Id, S = Join(c.Orders.Select(o => o.Qty).ToList()) });
        var expected = Memory.OrderBy(c => c.Id).Select(c => new { c.Id, S = Join(c.Orders.Select(o => o.Qty).ToList()) }).ToList();
        var actual = new List<object>();
        await foreach (var row in query.AsAsyncEnumerable().WithCancellation(Ct))
        {
            actual.Add(row);
        }

        Assert.Equal(expected.Cast<object>(), actual);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task First_and_single(bool split)
    {
        await using var db = fixture.Shop();
        var query = Mode(db.QxCustomers, split).AllowClientEvaluation().Where(c => c.Id == 3).Select(c => new { c.Id, S = Join(c.Orders.Select(o => o.Qty).ToList()) });
        var expected = Memory.Where(c => c.Id == 3).Select(c => new { c.Id, S = Join(c.Orders.Select(o => o.Qty).ToList()) }).Single();

        Assert.Equal(expected, await query.FirstAsync(Ct));
        Assert.Equal(expected, await query.SingleAsync(Ct));
        Assert.Equal(expected, await query.FirstOrDefaultAsync(Ct));
        Assert.Equal(expected, query.First());
        Assert.Equal(expected, query.Single());

        var ordered = Mode(db.QxCustomers, split).AllowClientEvaluation().OrderBy(c => c.Id).Select(c => new { c.Id, S = Join(c.Orders.Select(o => o.Qty).ToList()) });
        var first = Memory.OrderBy(c => c.Id).Select(c => new { c.Id, S = Join(c.Orders.Select(o => o.Qty).ToList()) }).First();
        Assert.Equal(first, await ordered.FirstAsync(Ct));
        Assert.Equal(first, ordered.First());
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Deferred_client_code_with_a_captured_variable_and_a_scalar_result(bool split)
    {
        await using var db = fixture.Shop();
        var prefix = "n=";
        var actual = await Mode(db.QxCustomers.Include(c => c.Orders), split).AllowClientEvaluation().OrderBy(c => c.Id).Select(c => prefix + CountOrders(c)).ToListAsync(Ct);
        var counts = await Mode(db.QxCustomers.Include(c => c.Orders), split).AllowClientEvaluation().OrderBy(c => c.Id).Select(c => CountOrders(c)).ToListAsync(Ct);
        Assert.Equal(Memory.OrderBy(c => c.Id).Select(c => prefix + CountOrders(c)), actual);
        Assert.Equal(Memory.OrderBy(c => c.Id).Select(c => CountOrders(c)), counts);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Deferred_client_code_still_rejects_null_for_a_non_nullable_value(bool split)
    {
        await using var db = fixture.Shop();
        var withValues = await Mode(db.QxOrders, split).AllowClientEvaluation().Where(o => o.Big != null).OrderBy(o => o.Id).Select(o => new { o.Id, Skus = JoinSkus(o.Lines.Select(l => l.Sku)), Big = (long)o.Big! }).ToListAsync(Ct);
        Assert.Equal(
            QxSeed.Orders.Where(o => o.Big != null).OrderBy(o => o.Id).Select(o => new { o.Id, Skus = JoinSkus(o.Lines.Select(l => l.Sku)), Big = (long)o.Big! }),
            withValues);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Mode(db.QxOrders, split).AllowClientEvaluation().OrderBy(o => o.Id).Select(o => new { o.Id, Skus = JoinSkus(o.Lines.Select(l => l.Sku)), Big = (long)o.Big! }).ToListAsync(Ct));
        Assert.Contains("NULL", error.Message, StringComparison.Ordinal);
    }

    private static string[] Flatten<T>(IEnumerable<(int Id, IEnumerable<T> Items)> rows) => [.. rows.Select(r => r.Id + ":" + string.Join(";", r.Items))];
}

[Collection(PostgreSqlQexecCollection.Name)]
public sealed class PostgreSqlClientProjectionTests(PostgreSqlQexecFixture fixture) : ClientProjectionTests(fixture);

[Collection(SqlServerQexecCollection.Name)]
public sealed class SqlServerClientProjectionTests(SqlServerQexecFixture fixture) : ClientProjectionTests(fixture);
