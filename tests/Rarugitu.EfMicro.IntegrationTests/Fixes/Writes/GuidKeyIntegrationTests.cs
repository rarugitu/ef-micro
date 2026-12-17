namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>W-13 (MAP-10): client-generated Guid keys follow the order the database sorts them in.</summary>
public abstract class GuidKeyIntegrationTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    protected async Task<List<WfxGuidKey>> InsertAsync(string batch)
    {
        await using var db = Fixture.Context();
        var rows = Enumerable.Range(0, 60).Select(i => new WfxGuidKey { Batch = batch, Seq = i }).ToList();
        foreach (var row in rows.Take(5))
        {
            await db.WfxGuidKeys.InsertAsync(row, Ct);
        }

        // Two batches (42 rows per command).
        await db.WfxGuidKeys.InsertRangeAsync(rows.Skip(5), Ct);
        return rows;
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlGuidKeyIntegrationTests(PostgreSqlWritesFixFixture fixture) : GuidKeyIntegrationTests(fixture)
{
    [Fact]
    public async Task Generated_keys_are_version_7_and_stored()
    {
        var batch = Unique("guid-pg");
        var rows = await InsertAsync(batch);

        Assert.All(rows, row => Assert.Equal(7, row.Id.Version));
        await using var db = Fixture.Context();
        var stored = await db.WfxGuidKeys.Where(r => r.Batch == batch).OrderBy(r => r.Seq).Select(r => r.Id).ToListAsync(Ct);
        Assert.Equal(rows.Select(r => r.Id), stored);
    }
}

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerGuidKeyIntegrationTests(SqlServerWritesFixFixture fixture) : GuidKeyIntegrationTests(fixture)
{
    [Fact]
    public async Task Generated_keys_sort_in_insertion_order_in_SQL_Server()
    {
        var batch = Unique("guid-ss");
        await InsertAsync(batch);

        await using var db = Fixture.Context();
        var bySqlServer = await db.WfxGuidKeys.Where(r => r.Batch == batch).OrderBy(r => r.Id).Select(r => r.Seq).ToListAsync(Ct);
        Assert.Equal(Enumerable.Range(0, 60), bySqlServer);
    }
}
