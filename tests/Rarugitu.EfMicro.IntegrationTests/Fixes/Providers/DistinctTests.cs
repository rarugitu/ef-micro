using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>DISTINCT combined with paging and aggregates.</summary>
public abstract class DistinctTests(TypesFixture fixture) : ProviderTestBase(fixture)
{
    [Fact]
    public async Task Distinct_rows_can_be_skipped_without_an_order()
    {
        await using var db = Db();
        var constant = 1;

        Assert.Single(await db.PvRows.Select(r => r.A).Distinct().Skip(1).ToListAsync(Ct));
        Assert.Single(await db.PvRows.Select(r => r.A).Distinct().Skip(1).Take(5).ToListAsync(Ct));
        Assert.Equal(2, (await db.PvRows.Select(r => new { r.A, r.B }).Distinct().Skip(1).ToListAsync(Ct)).Count);
        Assert.Equal(2, (await db.PvRows.Distinct().Skip(1).ToListAsync(Ct)).Count);
        Assert.Single(await db.PvRows.OrderBy(r => r.Id).Select(r => r.A).Distinct().Skip(1).ToListAsync(Ct));
        Assert.Single(await db.PvRows.Select(r => r.A).Distinct().OrderBy(a => constant).Skip(1).ToListAsync(Ct));
        Assert.Equal(1, await db.PvRows.Select(r => r.A).Distinct().Skip(1).CountAsync(Ct));
        Assert.Equal([true], await db.PvRows.Select(r => r.A).Distinct().OrderBy(a => a).Skip(1).ToListAsync(Ct));
    }

    [Fact]
    public async Task Minimum_and_maximum_of_distinct_values()
    {
        await using var db = Db();

        var actual = await db.PvRows.GroupBy(r => r.B)
            .Select(g => new
            {
                g.Key,
                Min = g.Select(r => r.A).Distinct().Min(),
                Max = g.Select(r => r.A).Distinct().Max(),
                Id = g.Select(r => r.Id).Distinct().Max(),
                Sum = g.Select(r => r.A ? 1 : 2).Distinct().Sum(),
            })
            .OrderBy(g => g.Key)
            .ToListAsync(Ct);

        Assert.Equal([(false, false, true, 2, 3), (true, true, true, 3, 1)], actual.Select(g => (g.Key, g.Min, g.Max, g.Id, g.Sum)));
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlDistinctTests(TypesPostgreSqlFixture fixture) : DistinctTests(fixture);

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerDistinctTests(TypesSqlServerFixture fixture) : DistinctTests(fixture);
