using System.Transactions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-1: InsertRangeAsync inside a TransactionScope is atomic also when its connection is not enlisted in the scope
/// (<c>Enlist=false</c>): it then uses its own local transaction.
/// </summary>
public abstract class TxFixEnlistmentTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    private static List<TxFixItem> RangeWithDuplicate(string p)
    {
        var range = Enumerable.Range(0, 60).Select(i => Item($"{p}r{i}")).ToList();
        range[50] = Item(p + "r3");
        return range;
    }

    [Fact]
    public async Task Failed_range_on_a_non_enlisted_connection_string_in_a_scope_writes_nothing()
    {
        var p = Unique("w1-cs");
        await using var db = Fixture.DbWithConnectionString(Fixture.NonEnlistingConnectionString);
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertRangeAsync(RangeWithDuplicate(p), Ct));
        }

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task Failed_range_on_a_closed_non_enlisting_user_connection_in_a_scope_writes_nothing()
    {
        var p = Unique("w1-conn");
        await using var connection = Fixture.CreateConnection();
        connection.ConnectionString = Fixture.NonEnlistingConnectionString;
        await using var db = Fixture.DbWithConnection(connection);
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertRangeAsync(RangeWithDuplicate(p), Ct));
        }

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_non_enlisted_range_in_a_scope_commits_on_its_own()
    {
        // Enlist=false keeps the connection out of the scope: the range is atomic by itself and not undone by the scope.
        var p = Unique("w1-own");
        await using var db = Fixture.DbWithConnectionString(Fixture.NonEnlistingConnectionString);
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.TxFixItems.InsertRangeAsync([Item(p + "a"), Item(p + "b")], Ct);
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_enlisted_range_belongs_to_the_scope(bool complete)
    {
        var p = Unique("w1-enl");
        await using var db = Fixture.Db();
        using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.TxFixItems.InsertRangeAsync([Item(p + "a"), Item(p + "b")], Ct);
            if (complete)
            {
                scope.Complete();
            }
        }

        Assert.Equal(complete ? 2 : 0, await Fixture.CountItemsAsync(p));
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixEnlistmentTests(PostgreSqlTxFixFixture fixture) : TxFixEnlistmentTests(fixture);

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixEnlistmentTests(SqlServerTxFixFixture fixture) : TxFixEnlistmentTests(fixture);
