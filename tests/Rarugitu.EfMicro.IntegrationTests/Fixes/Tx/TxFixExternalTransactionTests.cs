using System.Data.Common;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-13 (transactions): UseTransaction sets CurrentTransaction; a failed commit does not leave the context stuck; an
/// unregistered transaction on the configured connection gives a clear error for InsertRangeAsync.
/// </summary>
public abstract class TxFixExternalTransactionTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    [Fact]
    public async Task UseTransaction_sets_CurrentTransaction_and_null_clears_it()
    {
        var p = Unique("w13-cur");
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var db = Fixture.Db();

        db.UseTransaction(transaction);

        Assert.NotNull(db.CurrentTransaction);
        Assert.Same(transaction, db.CurrentTransaction.DbTransaction);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.BeginTransactionAsync(cancellationToken: Ct));
        await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);

        db.UseTransaction(null);

        Assert.Null(db.CurrentTransaction);
        await transaction.RollbackAsync(Ct);
        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task Committing_through_CurrentTransaction_commits_the_external_transaction()
    {
        var p = Unique("w13-commit");
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var db = Fixture.Db();
        db.UseTransaction(transaction);
        await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);

        await db.CurrentTransaction!.CommitAsync(Ct);

        Assert.Null(db.CurrentTransaction);
        await transaction.DisposeAsync();
        Assert.Equal(1, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task Disposing_the_wrapper_or_the_context_leaves_the_external_transaction_to_its_owner()
    {
        var p = Unique("w13-own");
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var db = Fixture.Db())
        {
            db.UseTransaction(transaction);
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await db.CurrentTransaction!.DisposeAsync();
            Assert.Null(db.CurrentTransaction);

            db.UseTransaction(transaction);
            await db.TxFixItems.InsertAsync(Item(p + "b"), Ct);
        }

        await transaction.CommitAsync(Ct);
        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task InsertRangeAsync_on_a_connection_with_an_unregistered_transaction_explains_UseTransaction()
    {
        var p = Unique("w13-unreg");
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var db = Fixture.DbWithConnection(connection);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.TxFixItems.InsertRangeAsync([Item(p + "a"), Item(p + "b")], Ct));

        Assert.Contains("UseTransaction", error.Message);
        Assert.NotNull(error.InnerException);

        // Registered, the same range joins the caller's transaction.
        db.UseTransaction(transaction);
        await db.TxFixItems.InsertRangeAsync([Item(p + "a"), Item(p + "b")], Ct);
        await transaction.CommitAsync(Ct);
        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixExternalTransactionTests(PostgreSqlTxFixFixture fixture) : TxFixExternalTransactionTests(fixture)
{
    [Fact]
    public async Task Single_row_writes_and_queries_on_a_connection_with_an_unregistered_transaction_run_in_it()
    {
        // Npgsql runs every command on the connection in its transaction, so only InsertRangeAsync (which begins its
        // own transaction) needs UseTransaction; the rest joins the caller's transaction (W-13, kept).
        var p = Unique("w13-pg-unreg");
        var existing = Item(p + "old");
        await using (var setup = Fixture.Db())
        {
            await setup.TxFixItems.InsertAsync(existing, Ct);
        }

        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var db = Fixture.DbWithConnection(connection);

        await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
        existing.Counter = 5;
        await db.TxFixItems.UpdateAsync(existing, Ct);
        Assert.Equal(2, await db.TxFixItems.CountAsync(i => i.Name.StartsWith(p), Ct));
        Assert.Equal(1, await db.TxFixItems.Where(i => i.Name == p + "a").ExecuteUpdateAsync(s => s.SetProperty(i => i.Counter, 7), Ct));

        await transaction.RollbackAsync(Ct);
        Assert.Equal(1, await Fixture.CountItemsAsync(p));
        Assert.Equal(0, await Fixture.CountAsync($"SELECT COUNT(*) FROM \"TxFixItems\" WHERE \"Name\" LIKE '{p}%' AND \"Counter\" <> 0"));
    }

    [Fact]
    public async Task A_commit_failing_in_the_database_ends_the_transaction()
    {
        var code = Unique("w13-deferred");
        await using var db = Fixture.Db();
        var tx = await db.BeginTransactionAsync(cancellationToken: Ct);
        await db.TxFixDeferreds.InsertAsync(new TxFixDeferred { Code = code }, Ct);
        await db.TxFixDeferreds.InsertAsync(new TxFixDeferred { Code = code }, Ct);

        var error = await Assert.ThrowsAnyAsync<DbException>(() => tx.CommitAsync(Ct));

        Assert.Equal("23505", error.SqlState);
        Assert.Null(db.CurrentTransaction);
        await tx.RollbackAsync(Ct);
        await tx.DisposeAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CommitAsync(Ct));
        Assert.Equal(0, await db.TxFixDeferreds.CountAsync(d => d.Code == code, Ct));
        await using (var next = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.TxFixDeferreds.InsertAsync(new TxFixDeferred { Code = code }, Ct);
            await next.CommitAsync(Ct);
        }

        Assert.Equal(1, await db.TxFixDeferreds.CountAsync(d => d.Code == code, Ct));
    }
}

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixExternalTransactionTests(SqlServerTxFixFixture fixture) : TxFixExternalTransactionTests(fixture)
{
    [Fact]
    public async Task Single_row_writes_and_queries_on_a_connection_with_an_unregistered_transaction_explain_UseTransaction()
    {
        // SqlClient rejects a command without the connection's transaction before sending it (W-13).
        var p = Unique("w13-ss-unreg");
        var existing = Item(p + "old");
        await using (var setup = Fixture.Db())
        {
            await setup.TxFixItems.InsertAsync(existing, Ct);
        }

        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var db = Fixture.DbWithConnection(connection);
        var operations = new (string Name, Func<Task> Run)[]
        {
            ("InsertAsync", () => db.TxFixItems.InsertAsync(Item(p + "a"), Ct)),
            ("UpdateAsync", () => db.TxFixItems.UpdateAsync(existing, Ct)),
            ("DeleteAsync", () => db.TxFixItems.DeleteAsync(existing, Ct)),
            ("a query", () => db.TxFixItems.Where(i => i.Name.StartsWith(p)).ToListAsync(Ct)),
            ("a query", () => db.TxFixItems.FirstOrDefaultAsync(i => i.Name == p + "old", Ct)),
            ("a query", () => db.TxFixItems.CountAsync(i => i.Name.StartsWith(p), Ct)),
            ("a query", () => Task.FromResult(db.TxFixItems.Where(i => i.Name.StartsWith(p)).ToList())),
            ("ExecuteUpdate", () => db.TxFixItems.Where(i => i.Name == p + "old").ExecuteUpdateAsync(s => s.SetProperty(i => i.Counter, 7), Ct)),
            ("ExecuteDelete", () => db.TxFixItems.Where(i => i.Name == p + "old").ExecuteDeleteAsync(Ct)),
        };

        foreach (var (name, run) in operations)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(run);

            Assert.StartsWith($"EF Micro: {name} could not run its command", error.Message);
            Assert.Contains("UseTransaction", error.Message);
            Assert.IsType<InvalidOperationException>(error.InnerException);
            Assert.Contains(error.InnerException.Message, error.Message);
        }

        // Registered, the same operations run in the caller's transaction.
        db.UseTransaction(transaction);
        await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
        existing.Counter = 5;
        await db.TxFixItems.UpdateAsync(existing, Ct);
        Assert.Equal(2, await db.TxFixItems.CountAsync(i => i.Name.StartsWith(p), Ct));
        await transaction.CommitAsync(Ct);
        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task The_explanation_keeps_SqlClients_message()
    {
        // The same exception type reports other misuse of the connection (here: a reader still open), so its message stays.
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var db = Fixture.DbWithConnection(connection);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        await using var reader = await command.ExecuteReaderAsync(Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.TxFixItems.CountAsync(Ct));

        Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Contains(error.InnerException.Message, error.Message);
    }
}
