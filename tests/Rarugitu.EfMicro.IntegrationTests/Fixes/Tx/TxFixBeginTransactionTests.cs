using System.Data;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>D-2: BeginTransactionAsync(CancellationToken) exists, as in EF Core.</summary>
public abstract class TxFixBeginTransactionTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    [Fact]
    public async Task BeginTransactionAsync_takes_a_cancellation_token_alone()
    {
        var p = Unique("d2");
        await using var db = Fixture.Db();

        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await tx.CommitAsync(Ct);
        }

        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable, Ct))
        {
            Assert.Equal(IsolationLevel.Serializable, tx.DbTransaction.IsolationLevel);
            await db.TxFixItems.InsertAsync(Item(p + "b"), Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_cancelled_token_does_not_start_a_transaction()
    {
        await using var db = Fixture.Db();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.BeginTransactionAsync(new CancellationToken(canceled: true)));

        Assert.Null(db.CurrentTransaction);
        await using var tx = await db.BeginTransactionAsync(Ct);
        Assert.Same(tx, db.CurrentTransaction);
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixBeginTransactionTests(PostgreSqlTxFixFixture fixture) : TxFixBeginTransactionTests(fixture);

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixBeginTransactionTests(SqlServerTxFixFixture fixture) : TxFixBeginTransactionTests(fixture);
