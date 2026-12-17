using System.Transactions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-6 follow-up: the per-scope TX-3 guard applies only to connections that enlist in the scope. A connection string
/// with <c>Enlist=false</c> keeps every operation on its own connection, outside the scope, as without a scope (CTX-4).
/// </summary>
public abstract class TxFixScopeGuardTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    [Fact]
    public async Task Overlapping_operations_on_a_non_enlisting_connection_string_in_a_scope_work_as_without_a_scope()
    {
        var p = Unique("guard-noenlist");
        await using var db = Fixture.DbWithConnectionString(Fixture.NonEnlistingConnectionString);
        await db.TxFixItems.InsertRangeAsync([Item(p + "a"), Item(p + "b")], Ct);
        using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await foreach (var item in db.TxFixItems.Where(i => i.Name.StartsWith(p)).AsAsyncEnumerable().WithCancellation(Ct))
            {
                item.Counter = 7;
                await db.TxFixItems.UpdateAsync(item, Ct);
            }

            foreach (var item in db.TxFixItems.Where(i => i.Name.StartsWith(p)).ToList())
            {
                Assert.Equal(7, await db.TxFixItems.Where(i => i.Id == item.Id).Select(i => i.Counter).SingleAsync(Ct));
            }

            scope.Complete();
        }

        Assert.Equal(2, await db.TxFixItems.CountAsync(i => i.Name.StartsWith(p) && i.Counter == 7, Ct));
    }

    [Fact]
    public async Task Overlapping_operations_on_an_enlisting_connection_in_a_scope_still_throw_TX3()
    {
        var p = Unique("guard-enlist");
        await using var db = Fixture.Db();
        await db.TxFixItems.InsertRangeAsync([Item(p + "a"), Item(p + "b")], Ct);
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await foreach (var item in db.TxFixItems.Where(i => i.Name.StartsWith(p)).AsAsyncEnumerable().WithCancellation(Ct))
                {
                    await db.TxFixItems.UpdateAsync(item, Ct);
                }
            });

            Assert.Contains("TX-3", error.Message);
        }
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixScopeGuardTests(PostgreSqlTxFixFixture fixture) : TxFixScopeGuardTests(fixture);

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixScopeGuardTests(SqlServerTxFixFixture fixture) : TxFixScopeGuardTests(fixture);
