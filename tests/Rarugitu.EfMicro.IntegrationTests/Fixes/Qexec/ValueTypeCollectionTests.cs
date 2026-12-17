namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexec;

/// <summary>
/// G-2: collection projections of value types outside the old hard-coded list (an enum, <c>short</c>, <c>long?</c>,
/// <c>DateOnly</c>) in single and split mode, compared with LINQ to Objects. The NativeAOT path (generated registrations)
/// is exercised by the AOT sample; these tests cover the runtime path the registrations feed.
/// </summary>
public abstract class ValueTypeCollectionTests(QexecFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<bool> Modes => new() { false, true };

    private static IQueryable<QxCustomer> Mode(IQueryable<QxCustomer> query, bool split) => split ? query.AsSplitQuery() : query.AsSingleQuery();

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Lists_of_enum_short_nullable_long_and_DateOnly(bool split)
    {
        await using var db = fixture.Shop();
        var actual = await Mode(db.QxCustomers, split).OrderBy(c => c.Id).Select(c => new
        {
            c.Id,
            Statuses = c.Orders.OrderBy(o => o.Id).Select(o => o.Status).ToList(),
            Smalls = c.Orders.OrderBy(o => o.Id).Select(o => o.Small).ToList(),
            Bigs = c.Orders.OrderBy(o => o.Id).Select(o => o.Big).ToList(),
            Days = c.Orders.OrderBy(o => o.Id).Select(o => o.Day).ToList(),
        }).ToListAsync(Ct);
        var expected = QxSeed.Customers.OrderBy(c => c.Id).Select(c => new
        {
            c.Id,
            Statuses = c.Orders.OrderBy(o => o.Id).Select(o => o.Status).ToList(),
            Smalls = c.Orders.OrderBy(o => o.Id).Select(o => o.Small).ToList(),
            Bigs = c.Orders.OrderBy(o => o.Id).Select(o => o.Big).ToList(),
            Days = c.Orders.OrderBy(o => o.Id).Select(o => o.Day).ToList(),
        }).ToList();

        Assert.Equal(expected.Select(e => e.Id), actual.Select(a => a.Id));
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Statuses, actual[i].Statuses);
            Assert.Equal(expected[i].Smalls, actual[i].Smalls);
            Assert.Equal(expected[i].Bigs, actual[i].Bigs);
            Assert.Equal(expected[i].Days, actual[i].Days);
        }

        Assert.Contains(actual, a => a.Bigs.Contains(null));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Sets_and_interface_typed_collections_of_an_enum(bool split)
    {
        await using var db = fixture.Shop();
        var actual = await Mode(db.QxCustomers, split).OrderBy(c => c.Id)
            .Select(c => new { c.Id, Set = c.Orders.Select(o => o.Status).ToHashSet(), Seq = c.Orders.OrderBy(o => o.Id).Select(o => o.Status) })
            .ToListAsync(Ct);
        var expected = QxSeed.Customers.OrderBy(c => c.Id)
            .Select(c => new { c.Id, Set = c.Orders.Select(o => o.Status).ToHashSet(), Seq = c.Orders.OrderBy(o => o.Id).Select(o => o.Status).ToList() })
            .ToList();

        Assert.Equal(expected.Select(e => e.Id), actual.Select(a => a.Id));
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.True(expected[i].Set.SetEquals(actual[i].Set));
            Assert.IsType<HashSet<QxStatus>>(actual[i].Set);
            Assert.Equal(expected[i].Seq, actual[i].Seq);
        }
    }
}

[Collection(PostgreSqlQexecCollection.Name)]
public sealed class PostgreSqlValueTypeCollectionTests(PostgreSqlQexecFixture fixture) : ValueTypeCollectionTests(fixture);

[Collection(SqlServerQexecCollection.Name)]
public sealed class SqlServerValueTypeCollectionTests(SqlServerQexecFixture fixture) : ValueTypeCollectionTests(fixture);
