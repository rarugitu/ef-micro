namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Infra;

/// <summary>REL-6: a filtered Include can be repeated with the same captured values, whatever they are at each execution.</summary>
public abstract class InfraSameIncludeFilterTests(InfraFixture fixture)
{
    [Fact]
    public async Task A_repeated_filter_loads_the_same_items()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = fixture.Db();
        for (var max = 5; max < 9; max++)
        {
            int[] ids = [1, 2, max];
            var query = db.InfraGroups
                .Include(g => g.Items.Where(i => i.Id < max && ids.Contains(i.Id))).ThenInclude(i => i.Group)
                .Include(g => g.Items.Where(i => i.Id < max && ids.Contains(i.Id)))
                .Where(g => g.Id < max);

            foreach (var groups in new[] { await query.ToListAsync(ct), await query.AsSplitQuery().ToListAsync(ct) })
            {
                Assert.Equal([1, 2], groups.SelectMany(g => g.Items).Select(i => i.Id).Order());
                Assert.All(groups.SelectMany(g => g.Items), i => Assert.NotNull(i.Group));
            }
        }
    }
}

[Collection(PostgreSqlInfraCollection.Name)]
public sealed class PostgreSqlInfraSameIncludeFilterTests(PostgreSqlInfraFixture fixture) : InfraSameIncludeFilterTests(fixture);

[Collection(SqlServerInfraCollection.Name)]
public sealed class SqlServerInfraSameIncludeFilterTests(SqlServerInfraFixture fixture) : InfraSameIncludeFilterTests(fixture);
