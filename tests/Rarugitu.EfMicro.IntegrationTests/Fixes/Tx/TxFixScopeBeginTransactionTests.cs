using System.Transactions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// TX-5: BeginTransactionAsync on a connection that belongs to a <see cref="TransactionScope"/> throws, as in EF Core.
/// SqlClient accepts it, and rolling that transaction back ends the scope's too: later writes in the scope would commit.
/// </summary>
public abstract class TxFixScopeBeginTransactionTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    [Fact]
    public async Task BeginTransactionAsync_in_a_scope_throws_and_nothing_escapes_the_scope()
    {
        var p = Unique("scope-begin");
        await using var db = Fixture.Db();
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.TxFixItems.InsertAsync(Item(p + "before"), Ct);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.BeginTransactionAsync(Ct));

            Assert.Contains("TransactionScope", error.Message);
            Assert.Null(db.CurrentTransaction);
            await db.TxFixItems.InsertAsync(Item(p + "after"), Ct);
        }

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BeginTransactionAsync_in_a_scope_throws_on_a_user_connection_and_leaves_its_state(bool open)
    {
        await using var connection = Fixture.CreateConnection();
        if (open)
        {
            await connection.OpenAsync(Ct);
        }

        var state = connection.State;
        await using var db = Fixture.DbWithConnection(connection);
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            Assert.Contains("TransactionScope", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.BeginTransactionAsync(Ct))).Message);
            Assert.Equal(state, connection.State);
        }

        await using var tx = await db.BeginTransactionAsync(Ct);
        Assert.Same(tx, db.CurrentTransaction);
    }

    [Fact]
    public async Task BeginTransactionAsync_in_a_scope_works_on_a_connection_that_does_not_enlist()
    {
        var p = Unique("scope-begin-noenlist");
        await using var db = Fixture.DbWithConnectionString(Fixture.NonEnlistingConnectionString);
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await using (var tx = await db.BeginTransactionAsync(Ct))
            {
                await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
                await tx.CommitAsync(Ct);
            }

            await using (await db.BeginTransactionAsync(Ct))
            {
                await db.TxFixItems.InsertAsync(Item(p + "b"), Ct);
            }
        }

        Assert.Equal(1, await Fixture.CountItemsAsync(p));
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixScopeBeginTransactionTests(PostgreSqlTxFixFixture fixture) : TxFixScopeBeginTransactionTests(fixture);

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixScopeBeginTransactionTests(SqlServerTxFixFixture fixture) : TxFixScopeBeginTransactionTests(fixture);
