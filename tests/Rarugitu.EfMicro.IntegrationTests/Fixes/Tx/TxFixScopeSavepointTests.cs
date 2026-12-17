using System.Transactions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-2 follow-up: a failed write in a TransactionScope undoes only itself, so completing the scope keeps the other
/// writes. On PostgreSQL a failed statement aborts the scope's transaction, and completing the scope then silently stored
/// nothing; writes on an enlisted connection now use a savepoint there. SQL Server needs none (a failed statement does
/// not abort its transaction).
/// </summary>
public abstract class TxFixScopeSavepointTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    protected static TransactionScope Scope() => new(TransactionScopeAsyncFlowOption.Enabled);

    [Fact]
    public async Task A_failed_InsertAsync_in_a_scope_does_not_lose_the_earlier_writes()
    {
        var p = Unique("scope-ins");
        await using var db = Fixture.Db();
        using (var scope = Scope())
        {
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertAsync(Item(p + "a"), Ct));
            await db.TxFixItems.InsertAsync(Item(p + "b"), Ct);
            scope.Complete();
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_failed_UpdateAsync_in_a_scope_does_not_lose_the_earlier_writes()
    {
        var p = Unique("scope-upd");
        await using var db = Fixture.Db();
        var b = Item(p + "b");
        await db.TxFixItems.InsertAsync(b, Ct);
        using (var scope = Scope())
        {
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            b.Name = p + "a";
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.UpdateAsync(b, Ct));
            scope.Complete();
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
        Assert.Equal(1, await db.TxFixItems.CountAsync(i => i.Name == p + "b", Ct));
    }

    [Fact]
    public async Task A_failed_write_on_an_open_enlisted_user_connection_in_a_scope_undoes_itself_only()
    {
        var p = Unique("scope-user");
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var db = Fixture.DbWithConnection(connection);
        using (var scope = Scope())
        {
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertAsync(Item(p + "a"), Ct));
            await db.TxFixItems.InsertAsync(Item(p + "b"), Ct);
            scope.Complete();
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task Writes_in_a_scope_still_roll_back_with_it()
    {
        var p = Unique("scope-rb");
        await using var db = Fixture.Db();
        using (Scope())
        {
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertAsync(Item(p + "a"), Ct));
            await db.TxFixItems.InsertRangeAsync([Item(p + "b"), Item(p + "c")], Ct);
        }

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixScopeSavepointTests(PostgreSqlTxFixFixture fixture) : TxFixScopeSavepointTests(fixture)
{
    [Fact]
    public async Task A_failed_InsertRangeAsync_in_a_scope_undoes_itself_only()
    {
        // Two batches (60 rows, 42 per batch), the second fails: the range's savepoint undoes the first one too.
        var p = Unique("scope-range");
        await using var db = Fixture.Db();
        using (var scope = Scope())
        {
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            var range = Enumerable.Range(0, 60).Select(i => Item($"{p}r{i}")).ToList();
            range[50] = Item(p + "a");
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertRangeAsync(range, Ct));
            await db.TxFixItems.InsertRangeAsync([Item(p + "b"), Item(p + "c")], Ct);
            scope.Complete();
        }

        Assert.Equal(3, await Fixture.CountItemsAsync(p));
    }
}

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixScopeSavepointTests(SqlServerTxFixFixture fixture) : TxFixScopeSavepointTests(fixture);
