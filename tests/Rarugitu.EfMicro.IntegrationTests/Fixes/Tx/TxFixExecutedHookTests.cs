using System.Data.Common;
using Rarugitu.EfMicro.Diagnostics;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-2 follow-up: an exception from an interceptor's executed hook after InsertAsync in a transaction does not undo the
/// insert, on every provider (PostgreSQL's savepoint is released by the command itself, SQL Server's was rolled back),
/// as for UpdateAsync/DeleteAsync and for InsertAsync outside a transaction.
/// </summary>
public abstract class TxFixExecutedHookTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    [Fact]
    public async Task An_executed_hook_failure_after_InsertAsync_in_a_transaction_keeps_the_row()
    {
        var p = Unique("hook-ins");
        var hook = new ThrowOnExecuted("INSERT");
        await using var db = Fixture.Db(o => o.AddInterceptors(hook));
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            hook.Armed = true;
            Assert.Equal("hook", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.TxFixItems.InsertAsync(Item(p + "b"), Ct))).Message);
            hook.Armed = false;
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task An_executed_hook_failure_after_UpdateAsync_in_a_transaction_keeps_the_change()
    {
        var p = Unique("hook-upd");
        var hook = new ThrowOnExecuted("UPDATE");
        await using var db = Fixture.Db(o => o.AddInterceptors(hook));
        var item = Item(p + "a");
        await db.TxFixItems.InsertAsync(item, Ct);
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            item.Counter = 9;
            hook.Armed = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.TxFixItems.UpdateAsync(item, Ct));
            hook.Armed = false;
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(1, await db.TxFixItems.CountAsync(i => i.Name == p + "a" && i.Counter == 9, Ct));
    }

    private sealed class ThrowOnExecuted(string operation) : IMicroCommandInterceptor
    {
        public volatile bool Armed;

        public ValueTask CommandExecutedAsync(DbCommand command, MicroCommandEventData eventData, CancellationToken cancellationToken)
            => Armed && eventData.Operation == operation ? throw new InvalidOperationException("hook") : default;
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixExecutedHookTests(PostgreSqlTxFixFixture fixture) : TxFixExecutedHookTests(fixture);

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixExecutedHookTests(SqlServerTxFixFixture fixture) : TxFixExecutedHookTests(fixture);
