#pragma warning disable EFMICRO001 // The provider SPI is experimental.
using System.Collections.Concurrent;
using System.Data.SqlTypes;
using Rarugitu.EfMicro.PostgreSql;
using Rarugitu.EfMicro.SqlServer;

namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

/// <summary>
/// W-13 (MAP-10): client-generated Guid keys sort in generation order the way the database compares them: SQL
/// Server-ordered Guids on SQL Server (SqlGuid compares as SQL Server does), version 7 on PostgreSQL (bytewise).
/// </summary>
public sealed class GuidKeyGenerationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void SQL_Server_keys_sort_in_generation_order_under_SQL_Servers_comparison()
    {
        var provider = new SqlServerDatabaseProvider();
        var keys = Enumerable.Range(0, 10_000).Select(_ => provider.GenerateGuidKey()).ToList();

        for (var i = 1; i < keys.Count; i++)
        {
            Assert.True(new SqlGuid(keys[i - 1]).CompareTo(new SqlGuid(keys[i])) < 0, $"Key {i} sorts before key {i - 1}.");
        }

        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public async Task SQL_Server_keys_stay_ordered_and_unique_across_threads_and_provider_instances()
    {
        var perThread = new ConcurrentBag<List<Guid>>();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(
            () =>
            {
                var provider = new SqlServerDatabaseProvider();
                perThread.Add(Enumerable.Range(0, 5_000).Select(_ => provider.GenerateGuidKey()).ToList());
            },
            Ct)));
        var later = new SqlServerDatabaseProvider().GenerateGuidKey();

        foreach (var keys in perThread)
        {
            for (var i = 1; i < keys.Count; i++)
            {
                Assert.True(new SqlGuid(keys[i - 1]).CompareTo(new SqlGuid(keys[i])) < 0);
            }
        }

        var all = perThread.SelectMany(k => k).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.All(all, key => Assert.True(new SqlGuid(key).CompareTo(new SqlGuid(later)) < 0));
    }

    [Fact]
    public void SQL_Server_keys_are_version_7_only_when_asked_for()
    {
        var ordered = Provider(o => { }).GenerateGuidKey();
        var version7 = Provider(o => o.UseVersion7GuidKeys()).GenerateGuidKey();
        var switchedBack = Provider(o => o.UseVersion7GuidKeys().UseVersion7GuidKeys(false)).GenerateGuidKey();

        Assert.True(IsSqlServerOrdered(ordered));
        Assert.True(IsSqlServerOrdered(switchedBack));
        Assert.False(IsSqlServerOrdered(version7));
        Assert.Equal(7, version7.Version);
    }

    [Fact]
    public void PostgreSQL_keys_are_version_7()
    {
        var key = new NpgsqlDatabaseProvider().GenerateGuidKey();

        Assert.Equal(7, key.Version);
    }

    [Fact]
    public async Task Inserts_take_the_key_from_the_configured_provider()
    {
        // SQL Server reads the inserted row count the statement selects; PostgreSQL takes the driver's.
        var connection = new WritesFakeConnection { Reader = _ => WritesFakeConnection.Rows([1]) };
        await using (var sqlServer = WritesUnitContext.Create(connection, sqlServer: true))
        {
            var entity = new WritesUnitGuidKeyed();
            await sqlServer.GuidKeyed.InsertAsync(entity, Ct);
            Assert.True(IsSqlServerOrdered(entity.Id));
        }

        await using (var postgres = WritesUnitContext.Create(connection, sqlServer: false))
        {
            var entity = new WritesUnitGuidKeyed();
            await postgres.GuidKeyed.InsertAsync(entity, Ct);
            Assert.Equal(7, entity.Id.Version);
        }

        var builder = new MicroContextOptionsBuilder().UseSqlServer(connection, o => o.UseVersion7GuidKeys());
        await using (var optedOut = new WritesUnitContext(builder.Options))
        {
            var entity = new WritesUnitGuidKeyed();
            await optedOut.GuidKeyed.InsertAsync(entity, Ct);
            Assert.False(IsSqlServerOrdered(entity.Id));
            Assert.Equal(7, entity.Id.Version);
        }
    }

    private static SqlServerDatabaseProvider Provider(Action<SqlServerOptionsBuilder> configure)
        => (SqlServerDatabaseProvider)new MicroContextOptionsBuilder().UseSqlServer("Server=unused", configure).Options.Provider!;

    /// <summary>
    /// Whether the bytes SQL Server compares first (10 to 15, then 8 and 9) hold a tick count close to now, as the SQL
    /// Server generator writes them (a random Guid matches with a chance of about 1 in 10 million).
    /// </summary>
    private static bool IsSqlServerOrdered(Guid guid)
    {
        var bytes = guid.ToByteArray();
        long counter = 0;
        foreach (var i in (int[])[10, 11, 12, 13, 14, 15, 8, 9])
        {
            counter = (counter << 8) | bytes[i];
        }

        return Math.Abs(counter - DateTime.UtcNow.Ticks) < TimeSpan.TicksPerDay;
    }
}
