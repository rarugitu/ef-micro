using System.Data;
using System.Data.Common;
using System.Transactions;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using IsolationLevel = System.Data.IsolationLevel;

namespace Rarugitu.EfMicro.IntegrationTests.Writes;

/// <summary>Transactions and connections (TX-1..TX-6) with writes, run once per provider.</summary>
public abstract class TransactionTests(IDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private bool IsSqlServer => fixture.Provider == ProviderKind.SqlServer;

    private string Q(string identifier) => fixture.Q(identifier);

    private static Product NewProduct(string sku) => new() { Sku = sku, Name = "Tx " + sku, Price = 1m, IsActive = true };

    private Task<long> CountSkuAsync(string prefix)
        => fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Products")} WHERE {Q("Sku")} LIKE '{prefix}%'", Ct);

    // ------------------------------------------------------------------ TX-2

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Rollback_undoes_inserts_updates_and_deletes()
    {
        await using var db = fixture.CreateContext();
        var prefix = TestData.Unique("RB");
        var existing = NewProduct(prefix + "-existing");
        await db.Products.InsertAsync(existing, Ct);

        await using (var transaction = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.Products.InsertAsync(NewProduct(prefix + "-one"), Ct);
            await db.Products.InsertRangeAsync([NewProduct(prefix + "-two"), NewProduct(prefix + "-three")], Ct);
            existing.Name = "changed in transaction";
            await db.Products.UpdateAsync(existing, Ct);
            Assert.Equal(4, await db.Products.CountAsync(p => p.Sku == prefix + "-existing" || p.Sku == prefix + "-one" || p.Sku == prefix + "-two" || p.Sku == prefix + "-three", Ct));
            await transaction.RollbackAsync(Ct);
        }

        Assert.Equal(1, await CountSkuAsync(prefix));
        Assert.Equal(1, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Products")} WHERE {Q("Id")} = {existing.Id} AND {Q("Version")} = 0", Ct));

        await using (var transaction = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            existing.Version = 0;
            await db.Products.DeleteAsync(existing, Ct);
            // Disposed without commit: rolled back.
        }

        Assert.Null(db.CurrentTransaction);
        Assert.Equal(1, await CountSkuAsync(prefix));
    }

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Completed_transactions_reject_further_use()
    {
        await using var db = fixture.CreateContext();
        var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.BeginTransactionAsync(cancellationToken: Ct));

        await transaction.CommitAsync(Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.CommitAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.RollbackAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.CreateSavepointAsync("sp", Ct));
        await transaction.DisposeAsync();
        await transaction.DisposeAsync();
        Assert.Null(db.CurrentTransaction);

        // The context works without a transaction again, and can begin a new one.
        Assert.Equal(1, await db.Products.CountAsync(p => p.Id == 1, Ct));
        await using var next = await db.BeginTransactionAsync(cancellationToken: Ct);
        Assert.Same(next, db.CurrentTransaction);
    }

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Isolation_level_is_applied()
    {
        await using var db = fixture.CreateContext();
        await using var transaction = await db.BeginTransactionAsync(IsolationLevel.Serializable, Ct);

        await using var command = transaction.DbTransaction.Connection!.CreateCommand();
        command.Transaction = transaction.DbTransaction;
        command.CommandText = IsSqlServer
            ? "SELECT transaction_isolation_level FROM sys.dm_exec_sessions WHERE session_id = @@SPID"
            : "SELECT current_setting('transaction_isolation')";
        var level = await command.ExecuteScalarAsync(Ct);

        Assert.Equal(IsSqlServer ? "4" : "serializable", Convert.ToString(level, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    [Trait("Requirement", "TX-1")]
    [Trait("Requirement", "WRT-2")]
    public async Task Failed_InsertRange_inside_a_transaction_rolls_back_only_itself()
    {
        await using var db = fixture.CreateContext();
        var prefix = TestData.Unique("SP");
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);
        await db.Products.InsertAsync(NewProduct(prefix + "-before"), Ct);
        var range = Enumerable.Range(0, 60).Select(i => NewProduct($"{prefix}-r{i}")).ToList();
        range[50] = NewProduct("SKU-001");

        await Assert.ThrowsAsync<MicroUpdateException>(() => db.Products.InsertRangeAsync(range, Ct));

        // The range was undone through a savepoint; the transaction is still usable (also on PostgreSQL).
        await db.Products.InsertAsync(NewProduct(prefix + "-after"), Ct);
        await transaction.CommitAsync(Ct);
        Assert.Equal(2, await CountSkuAsync(prefix));
    }

    // ------------------------------------------------------------------ TX-3

    [Fact]
    [Trait("Requirement", "TX-3")]
    public async Task Concurrent_writes_during_a_transaction_throw()
    {
        await using var db = fixture.CreateContext();
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);

        await using (var enumerator = db.Products.AsAsyncEnumerable().GetAsyncEnumerator(Ct))
        {
            Assert.True(await enumerator.MoveNextAsync());
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Products.InsertAsync(NewProduct(TestData.Unique("C")), Ct));
            Assert.Contains("while a transaction is active", error.Message);
        }

        // Awaiting each operation in turn is fine.
        await db.Products.InsertAsync(NewProduct(TestData.Unique("C")), Ct);
        await transaction.RollbackAsync(Ct);
    }

    // ------------------------------------------------------------------ TX-4

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Requirement", "TX-4")]
    [Trait("Requirement", "CTX-5")]
    public async Task User_connection_is_left_open_or_closed_as_found_and_never_disposed(bool openBefore)
    {
        await using var connection = fixture.CreateConnection();
        if (openBefore)
        {
            await connection.OpenAsync(Ct);
        }

        var expected = openBefore ? ConnectionState.Open : ConnectionState.Closed;
        var prefix = TestData.Unique("UC");
        await using (var db = fixture.CreateContext(configure: o => UseConnection(o, connection)))
        {
            var product = NewProduct(prefix + "-a");
            await db.Products.InsertAsync(product, Ct);
            Assert.Equal(expected, connection.State);
            await db.Products.InsertRangeAsync([NewProduct(prefix + "-b"), NewProduct(prefix + "-c")], Ct);
            Assert.Equal(expected, connection.State);
            product.Name = "updated";
            await db.Products.UpdateAsync(product, Ct);
            Assert.Equal(expected, connection.State);

            await using (var transaction = await db.BeginTransactionAsync(cancellationToken: Ct))
            {
                await db.Products.DeleteAsync(product, Ct);
                await transaction.CommitAsync(Ct);
            }

            Assert.Equal(expected, connection.State);
        }

        // Not disposed: still usable after the context is gone.
        if (!openBefore)
        {
            await connection.OpenAsync(Ct);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {Q("Products")} WHERE {Q("Sku")} LIKE '{prefix}%'";
        Assert.Equal(2L, Convert.ToInt64(await command.ExecuteScalarAsync(Ct)));
    }

    [Fact]
    [Trait("Requirement", "TX-4")]
    public async Task UseTransaction_shares_writes_with_raw_ADO_NET()
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var db = fixture.CreateContext();
        db.UseTransaction(transaction);
        var product = NewProduct(TestData.Unique("RAW"));
        await db.Products.InsertAsync(product, Ct);

        // Raw ADO.NET changes the row in the same transaction; EF Micro sees it and updates on top.
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"UPDATE {Q("Products")} SET {Q("Version")} = 7 WHERE {Q("Id")} = {product.Id}";
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.Products.UpdateAsync(product, Ct));
        product.Version = 7;
        await db.Products.UpdateAsync(product, Ct);
        Assert.Equal(8, product.Version);
        await db.Products.DeleteAsync(product, Ct);
        await transaction.CommitAsync(Ct);
        db.UseTransaction(null);

        Assert.Equal(0, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Products")} WHERE {Q("Id")} = {product.Id}", Ct));
        Assert.Equal(ConnectionState.Open, connection.State);
    }

    [Fact]
    [Trait("Requirement", "TX-4")]
    public async Task UseTransaction_rejects_a_transaction_of_another_connection()
    {
        await using var configured = fixture.CreateConnection();
        await using var other = fixture.CreateConnection();
        await other.OpenAsync(Ct);
        await using var transaction = await other.BeginTransactionAsync(Ct);
        await using var db = fixture.CreateContext(configure: o => UseConnection(o, configured));

        var error = Assert.Throws<InvalidOperationException>(() => db.UseTransaction(transaction));

        Assert.Contains("different connection", error.Message);
    }

    // ------------------------------------------------------------------ TX-5

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Requirement", "TX-5")]
    public async Task Ambient_TransactionScope_is_honored(bool complete)
    {
        await using var db = fixture.CreateContext();
        var prefix = TestData.Unique("TS");

        using (var scope = new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            var product = NewProduct(prefix + "-a");
            await db.Products.InsertAsync(product, Ct);
            await db.Products.InsertRangeAsync([NewProduct(prefix + "-b"), NewProduct(prefix + "-c")], Ct);
            product.Name = "in scope";
            await db.Products.UpdateAsync(product, Ct);
            if (complete)
            {
                scope.Complete();
            }
        }

        Assert.Equal(complete ? 3 : 0, await CountSkuAsync(prefix));
    }

    [Fact]
    [Trait("Requirement", "TX-5")]
    public async Task Open_user_connection_is_enlisted_in_the_ambient_transaction()
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var db = fixture.CreateContext(configure: o => UseConnection(o, connection));
        var prefix = TestData.Unique("TE");

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.Products.InsertAsync(NewProduct(prefix + "-a"), Ct);
            await db.Products.InsertRangeAsync([NewProduct(prefix + "-b"), NewProduct(prefix + "-c")], Ct);
        }

        Assert.Equal(0, await CountSkuAsync(prefix));
    }

    // ------------------------------------------------------------------ TX-6

    [Fact]
    [Trait("Requirement", "TX-6")]
    public async Task Savepoints_roll_back_part_of_a_transaction()
    {
        await using var db = fixture.CreateContext();
        var prefix = TestData.Unique("SV");
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);
        Assert.True(transaction.SupportsSavepoints);

        await db.Products.InsertAsync(NewProduct(prefix + "-kept"), Ct);
        await transaction.CreateSavepointAsync("before_discarded", Ct);
        await db.Products.InsertAsync(NewProduct(prefix + "-discarded"), Ct);
        await transaction.RollbackToSavepointAsync("before_discarded", Ct);
        await transaction.CreateSavepointAsync("second", Ct);
        await db.Products.InsertAsync(NewProduct(prefix + "-also-kept"), Ct);
        await transaction.ReleaseSavepointAsync("second", Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal(2, await CountSkuAsync(prefix));
        Assert.Equal(0, await CountSkuAsync(prefix + "-discarded"));
    }

    private void UseConnection(MicroContextOptionsBuilder options, DbConnection connection)
    {
        if (IsSqlServer)
        {
            options.UseSqlServer(connection);
        }
        else
        {
            options.UseNpgsql(connection);
        }
    }
}

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlTransactionTests(PostgreSqlFixture fixture) : TransactionTests(fixture);

[Collection(SqlServerCollection.Name)]
public sealed class SqlServerTransactionTests(SqlServerFixture fixture) : TransactionTests(fixture);
