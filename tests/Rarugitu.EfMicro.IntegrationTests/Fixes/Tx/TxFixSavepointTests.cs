using System.Data.Common;
using Rarugitu.EfMicro.Diagnostics;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-2: a failed single-row write inside a transaction undoes only itself (savepoint), so the transaction stays usable
/// (on PostgreSQL a failed statement otherwise aborts the whole transaction); CommitAsync never reports success for a
/// transaction the database rolled back; failed ranges do not leave their savepoint behind.
/// </summary>
public abstract class TxFixSavepointTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    [Fact]
    public async Task Failed_InsertAsync_in_a_transaction_leaves_it_usable()
    {
        var p = Unique("w2-ins");
        await using var db = Fixture.Db();
        await using (var tx = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertAsync(Item(p + "a"), Ct));

            await db.TxFixItems.InsertAsync(Item(p + "b"), Ct);
            Assert.Equal(2, await db.TxFixItems.CountAsync(i => i.Name.StartsWith(p), Ct));
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task Failed_UpdateAsync_in_a_transaction_undoes_only_itself()
    {
        var p = Unique("w2-upd");
        await using var db = Fixture.Db();
        await using (var tx = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            var a = Item(p + "a", 1);
            var b = Item(p + "b", 2);
            await db.TxFixItems.InsertRangeAsync([a, b], Ct);
            b.Name = a.Name;
            b.Counter = 20;
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.UpdateAsync(b, Ct));

            a.Counter = 10;
            await db.TxFixItems.UpdateAsync(a, Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(1, await Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("TxFixItems")} WHERE {Fixture.Q("Name")} = '{p}a' AND {Fixture.Q("Counter")} = 10"));
        Assert.Equal(1, await Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("TxFixItems")} WHERE {Fixture.Q("Name")} = '{p}b' AND {Fixture.Q("Counter")} = 2"));
    }

    [Fact]
    public async Task Failed_InsertAsync_in_an_external_transaction_leaves_it_usable()
    {
        var p = Unique("w2-ext");
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using (var transaction = await connection.BeginTransactionAsync(cancellationToken: Ct))
        {
            await using var db = Fixture.Db();
            db.UseTransaction(transaction);
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertAsync(Item(p + "a"), Ct));
            await db.TxFixItems.InsertAsync(Item(p + "b"), Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_write_failing_before_it_reaches_the_database_leaves_the_transaction_usable()
    {
        var p = Unique("w2-client");
        var interceptor = new FailOnceInterceptor();
        await using var db = Fixture.Db(o => o.AddInterceptors(interceptor));
        await using (var tx = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            interceptor.Armed = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.TxFixItems.InsertAsync(Item(p + "b"), Ct));
            var b = Item(p + "a", 5);
            b.Id = (await db.TxFixItems.SingleAsync(i => i.Name == p + "a", Ct)).Id;
            interceptor.Armed = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.TxFixItems.UpdateAsync(b, Ct));

            await db.TxFixItems.InsertAsync(Item(p + "c"), Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task Successful_writes_in_a_transaction_are_committed_with_their_generated_values()
    {
        var p = Unique("w2-ok");
        await using var db = Fixture.Db();
        var a = Item(p + "a", 1);
        await using (var tx = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.TxFixItems.InsertAsync(a, Ct);
            Assert.True(a.Id > 0);
            a.Counter = 2;
            await db.TxFixItems.UpdateAsync(a, Ct);
            var b = Item(p + "b");
            await db.TxFixItems.InsertAsync(b, Ct);
            await db.TxFixItems.DeleteAsync(b, Ct);
            var missing = Item(p + "missing");
            missing.Id = -1;
            await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.TxFixItems.UpdateAsync(missing, Ct));
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(1, await Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("TxFixItems")} WHERE {Fixture.Q("Id")} = {a.Id} AND {Fixture.Q("Counter")} = 2"));
        Assert.Equal(1, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task Failed_range_in_a_transaction_leaves_it_usable()
    {
        var p = Unique("w2-range");
        await using var db = Fixture.Db();
        await using (var tx = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.TxFixItems.InsertAsync(Item(p + "dup"), Ct);
            var range = Enumerable.Range(0, 60).Select(i => Item($"{p}r{i}")).ToList();
            range[50] = Item(p + "dup");
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertRangeAsync(range, Ct));
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertRangeAsync(range, Ct));

            await db.TxFixItems.InsertAsync(Item(p + "after"), Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }
}

/// <summary>Throws from the interceptor hook once armed: the command never reaches the database.</summary>
internal sealed class FailOnceInterceptor : IMicroCommandInterceptor
{
    public bool Armed { get; set; }

    public void CommandExecuting(DbCommand command, MicroCommandEventData eventData)
    {
        if (Armed)
        {
            Armed = false;
            throw new InvalidOperationException("interceptor refused the command");
        }
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixSavepointTests(PostgreSqlTxFixFixture fixture) : TxFixSavepointTests(fixture)
{
    [Fact]
    public async Task Failed_range_does_not_leave_its_savepoint_defined()
    {
        var p = Unique("w2-sp");
        await using var db = Fixture.Db();
        await using var tx = await db.BeginTransactionAsync(cancellationToken: Ct);
        await db.TxFixItems.InsertAsync(Item(p + "dup"), Ct);
        await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertRangeAsync([Item(p + "x"), Item(p + "dup")], Ct));
        await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertAsync(Item(p + "dup"), Ct));

        // Npgsql 10 quotes a savepoint name only when it has to (e.g. upper case), so a reserved word such as "check" fails.
        await tx.CreateSavepointAsync("check_point", Ct);
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => RawAsync(tx, "RELEASE SAVEPOINT \"__EFMicroSavepoint\""));
        Assert.Equal("3B001", error.SqlState);
        await tx.RollbackToSavepointAsync("check_point", Ct);
        await tx.CommitAsync(Ct);
        Assert.Equal(1, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task Commit_of_a_transaction_PostgreSQL_aborted_throws_and_saves_nothing()
    {
        var p = Unique("w2-commit");
        await using var db = Fixture.Db();
        var tx = await db.BeginTransactionAsync(cancellationToken: Ct);
        await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => RawAsync(tx, "SELECT 1/0"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CommitAsync(Ct));

        Assert.Contains("rolled back", error.Message);
        Assert.Equal("25P02", Assert.IsType<Npgsql.PostgresException>(error.InnerException).SqlState);
        Assert.Equal(0, await Fixture.CountItemsAsync(p));

        // The context is not stuck: the transaction ended, a new one works.
        Assert.Null(db.CurrentTransaction);
        await tx.RollbackAsync(Ct);
        await tx.DisposeAsync();
        await using (var next = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.TxFixItems.InsertAsync(Item(p + "b"), Ct);
            await next.CommitAsync(Ct);
        }

        Assert.Equal(1, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task Commit_after_a_failed_query_in_the_transaction_throws()
    {
        var p = Unique("w2-query");
        await using var db = Fixture.Db();
        await using var tx = await db.BeginTransactionAsync(cancellationToken: Ct);
        await db.TxFixItems.InsertAsync(Item(p + "a", 0), Ct);
        await Assert.ThrowsAnyAsync<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => 10 / i.Counter).ToListAsync(Ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CommitAsync(Ct));

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    private static async Task RawAsync(MicroTransaction tx, string sql)
    {
        await using var command = tx.DbTransaction.Connection!.CreateCommand();
        command.Transaction = tx.DbTransaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Ct);
    }
}

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixSavepointTests(SqlServerTxFixFixture fixture) : TxFixSavepointTests(fixture);
