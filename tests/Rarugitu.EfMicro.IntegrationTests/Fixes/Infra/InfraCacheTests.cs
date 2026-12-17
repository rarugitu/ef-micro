using System.Linq.Expressions;
using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Rarugitu.EfMicro.Query;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Infra;

/// <summary>
/// A-2: with more query shapes than the caches hold, the least recently used plans are evicted and compiled again, and
/// every execution still returns the rows LINQ to Objects returns. Dynamic TagWith texts share one plan.
/// </summary>
public abstract class InfraCacheTests(InfraFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary><c>i => i.Rank &gt;= min &amp;&amp; i.GroupId != group</c> with constant nodes: one shape (and plan) per pair of values.</summary>
    private static Expression<Func<InfraItem, bool>> Dynamic(int min, int group)
    {
        var i = Expression.Parameter(typeof(InfraItem), "i");
        return Expression.Lambda<Func<InfraItem, bool>>(
            Expression.AndAlso(
                Expression.GreaterThanOrEqual(Expression.Property(i, nameof(InfraItem.Rank)), Expression.Constant(min)),
                Expression.NotEqual(Expression.Property(i, nameof(InfraItem.GroupId)), Expression.Constant(group))),
            i);
    }

    [Fact]
    public async Task Evicted_plans_are_compiled_again_and_return_the_right_rows()
    {
        await using var db = new InfraEvictionDb(fixture.Options<InfraEvictionDb>());
        var pipeline = (QueryPipeline)db.Services.QueryPipeline;
        pipeline.CreateCaches(6);

        for (var round = 0; round < 2; round++)
        {
            for (var min = 0; min < 11; min++)
            {
                var group = 1 + (min % 3);
                var expected = InfraSeed.Items.Where(Dynamic(min, group).Compile()).OrderBy(i => i.Id).Select(i => i.Id).ToList();

                var actual = await db.InfraItems.Where(Dynamic(min, group)).OrderBy(i => i.Id).Select(i => i.Id).ToListAsync(Ct);
                var sync = db.InfraItems.Where(Dynamic(min, group)).OrderBy(i => i.Id).Select(i => i.Id).ToList();
                var count = await db.InfraItems.Where(Dynamic(min, group)).CountAsync(Ct);

                Assert.Equal(expected, actual);
                Assert.Equal(expected, sync);
                Assert.Equal(expected.Count, count);
                Assert.InRange(pipeline.CachedPlanCount, 1, 6);
                Assert.InRange(pipeline.CachedShapeCount, 1, 6);
            }
        }
    }

    [Fact]
    public async Task Dynamic_tags_share_one_plan_and_reach_the_database()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        await using var db = new InfraEvictionDb(fixture.Options<InfraEvictionDb>(b => b.UseLoggerFactory(loggerFactory)));
        var pipeline = (QueryPipeline)db.Services.QueryPipeline;
        pipeline.CreateCaches(100);
        var rank = 5;

        for (var request = 0; request < 10; request++)
        {
            var ids = await db.InfraItems.TagWith($"request {request}").Where(i => i.Rank == rank).OrderBy(i => i.Id).Select(i => i.Id).ToListAsync(Ct);
            var deleted = await db.InfraItems.TagWith($"cleanup {request}").Where(i => i.Rank > 100).ExecuteDeleteAsync(Ct);

            Assert.Equal(InfraSeed.Items.Where(i => i.Rank == rank).Select(i => i.Id).Order(), ids);
            Assert.Equal(0, deleted);
            Assert.Contains(logs.Messages, m => m.Message.Contains($"-- request {request}\n", StringComparison.Ordinal) && m.Message.Contains("SELECT", StringComparison.Ordinal));
            Assert.Contains(logs.Messages, m => m.Message.Contains($"-- cleanup {request}\n", StringComparison.Ordinal) && m.Message.Contains("DELETE", StringComparison.Ordinal));
        }

        Assert.Equal(1, pipeline.CachedPlanCount);
        Assert.Equal(1, pipeline.CachedShapeCount);
        Assert.Equal(1, pipeline.CachedWritePlanCount);
    }
}

[Collection(PostgreSqlInfraCollection.Name)]
public sealed class PostgreSqlInfraCacheTests(PostgreSqlInfraFixture fixture) : InfraCacheTests(fixture);

[Collection(SqlServerInfraCollection.Name)]
public sealed class SqlServerInfraCacheTests(SqlServerInfraFixture fixture) : InfraCacheTests(fixture);
