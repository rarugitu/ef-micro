using System.Transactions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-6: inside a TransactionScope an operation that overlaps another one on the same context gets the TX-3
/// "concurrent operation" error instead of a second connection (which would not see the first one's uncommitted rows,
/// could block on its locks, or make the transaction distributed).
/// </summary>
public abstract class TxFixAmbientGuardTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    [Fact]
    public async Task A_write_while_a_query_streams_in_a_scope_throws_TX3()
    {
        var p = Unique("w6-stream");
        await using var db = Fixture.Db();
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            var item = Item(p + "a");
            await db.TxFixItems.InsertAsync(item, Ct);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await foreach (var i in db.TxFixItems.Where(x => x.Id == item.Id).AsAsyncEnumerable().WithCancellation(Ct))
                {
                    i.Counter = 1;
                    await db.TxFixItems.UpdateAsync(i, Ct);
                }
            });
            Assert.Contains("while a transaction is active", error.Message);
            Assert.Contains("TX-3", error.Message);

            // The guard was released with the enumerator: sequential operations in the scope work.
            item.Counter = 2;
            await db.TxFixItems.UpdateAsync(item, Ct);
            Assert.Equal(2, (await db.TxFixItems.SingleAsync(x => x.Id == item.Id, Ct)).Counter);
        }

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_query_while_a_synchronous_query_streams_in_a_scope_throws_TX3()
    {
        var p = Unique("w6-sync");
        await using var db = Fixture.Db();
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.TxFixItems.InsertRangeAsync([Item(p + "a"), Item(p + "b")], Ct);
            var error = Assert.Throws<InvalidOperationException>(() =>
            {
                foreach (var unused in db.TxFixItems.Where(i => i.Name.StartsWith(p)).AsEnumerable())
                {
                    _ = db.TxFixItems.Count();
                }
            });
            Assert.Contains("TX-3", error.Message);
            Assert.Equal(2, db.TxFixItems.Count(i => i.Name.StartsWith(p)));
        }
    }

    [Fact]
    public async Task Overlapping_operations_in_different_scopes_do_not_conflict()
    {
        var p = Unique("w6-two");
        await using var db = Fixture.Db();

        // The outer row is committed first and every scope reads committed data: with TransactionScope's default
        // Serializable isolation, SQL Server's range and row locks would make the other flows wait for the outer
        // transaction, which waits for them.
        await db.TxFixItems.InsertAsync(Item(p + "outer"), Ct);
        var readCommitted = new TransactionOptions { IsolationLevel = System.Transactions.IsolationLevel.ReadCommitted };
        using (var outer = new TransactionScope(TransactionScopeOption.Required, readCommitted, TransactionScopeAsyncFlowOption.Enabled))
        {
            await using (var stream = db.TxFixItems.Where(i => i.Name == p + "outer").AsAsyncEnumerable().GetAsyncEnumerator(Ct))
            {
                Assert.True(await stream.MoveNextAsync());

                // Another flow with its own transaction, and one with none, may overlap the open stream.
                await Task.Run(async () =>
                {
                    using var inner = new TransactionScope(TransactionScopeOption.RequiresNew, readCommitted, TransactionScopeAsyncFlowOption.Enabled);
                    await db.TxFixItems.InsertAsync(Item(p + "inner"), Ct);
                    inner.Complete();
                }, Ct);
                await Task.Run(async () =>
                {
                    using var none = new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);
                    Assert.Equal(1, await db.TxFixItems.CountAsync(i => i.Name == p + "inner", Ct));
                }, Ct);
            }

            outer.Complete();
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixAmbientGuardTests(PostgreSqlTxFixFixture fixture) : TxFixAmbientGuardTests(fixture);

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixAmbientGuardTests(SqlServerTxFixFixture fixture) : TxFixAmbientGuardTests(fixture);
