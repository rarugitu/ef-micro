using System.Data;
using System.Data.Common;
using System.Transactions;
using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;
using IsolationLevel = System.Data.IsolationLevel;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

/// <summary>TX: transactions and connections. Tests write PlainRows marked with a unique Name.</summary>
public abstract class TxSpecTests(SpecFixture fixture) : SpecTestBase(fixture)
{
    private Task<long> RawCountAsync(string name)
        => Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("PlainRows")} WHERE {Fixture.Q("Name")} = '{name}'", Ct);

    private static async Task<long> CountInAsync(DbConnection connection, DbTransaction? transaction, string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private string CountSql(string name) => $"SELECT COUNT(*) FROM {Fixture.Q("PlainRows")} WHERE {Fixture.Q("Name")} = '{name}'";

    // ------------------------------------------------------------------ TX-1

    [Fact]
    [Trait("Requirement", "TX-1")]
    public async Task Each_write_outside_a_transaction_commits_on_its_own()
    {
        var name = Unique("tx1");
        await using (var db = Fixture.Write())
        {
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);
            await db.PlainRows.InsertRangeAsync([new PlainRow { Name = name, Counter = 2 }, new PlainRow { Name = name, Counter = 3 }], Ct);
            Assert.Null(db.CurrentTransaction);
        }

        Assert.Equal(3L, await RawCountAsync(name));
    }

    // ------------------------------------------------------------------ TX-2

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Commit_makes_every_write_in_the_transaction_durable()
    {
        var name = Unique("commit");
        await using var db = Fixture.Write();

        await using (var tx = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            Assert.Same(tx, db.CurrentTransaction);
            var row = new PlainRow { Name = name, Counter = 1 };
            await db.PlainRows.InsertAsync(row, Ct);
            await db.PlainRows.InsertRangeAsync([new PlainRow { Name = name, Counter = 2 }], Ct);
            row.Counter = 10;
            await db.PlainRows.UpdateAsync(row, Ct);
            await db.PlainRows.Where(r => r.Name == name && r.Counter == 2).ExecuteUpdateAsync(s => s.SetProperty(r => r.Counter, 20), Ct);
            Assert.Equal(2, await db.PlainRows.CountAsync(r => r.Name == name, Ct));
            await tx.CommitAsync(Ct);
        }

        Assert.Null(db.CurrentTransaction);
        Assert.Equal(2L, await RawCountAsync(name));
        AssertSeq([10, 20], Sorted((await db.PlainRows.Where(r => r.Name == name).ToListAsync(Ct)).Select(r => r.Counter)));
    }

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Disposing_without_commit_rolls_back()
    {
        var name = Unique("dispose");
        await using var db = Fixture.Write();

        await using (var tx = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);
            Assert.Equal(1, await db.PlainRows.CountAsync(r => r.Name == name, Ct));
        }

        Assert.Null(db.CurrentTransaction);
        Assert.Equal(0L, await RawCountAsync(name));
        Assert.Equal(0, await db.PlainRows.CountAsync(r => r.Name == name, Ct));
    }

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Synchronous_dispose_without_commit_rolls_back()
    {
        var name = Unique("sync-dispose");
        await using var db = Fixture.Write();

        using (await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);
        }

        Assert.Equal(0L, await RawCountAsync(name));
    }

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Explicit_rollback_discards_inserts_updates_and_bulk_deletes()
    {
        var name = Unique("rollback");
        var id = await Fixture.InsertRawAsync("PlainRows", new Dictionary<string, string> { ["Name"] = $"'{name}'", ["Counter"] = "1" }, Ct);
        await using var db = Fixture.Write();

        await using (var tx = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 2 }, Ct);
            await db.PlainRows.UpdateAsync(new PlainRow { Id = id, Name = name, Counter = 99 }, Ct);
            await db.PlainRows.Where(r => r.Name == name).ExecuteDeleteAsync(Ct);
            await tx.RollbackAsync(Ct);
        }

        Assert.Equal(1L, await RawCountAsync(name));
        Assert.Equal(1, (await db.PlainRows.SingleAsync(r => r.Id == id, Ct)).Counter);
    }

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Disposing_the_context_rolls_back_its_open_transaction()
    {
        var name = Unique("ctx-dispose");
        await using (var db = Fixture.Write())
        {
            await db.BeginTransactionAsync(cancellationToken: Ct);
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);
        }

        Assert.Equal(0L, await RawCountAsync(name));
    }

    [Theory]
    [Trait("Requirement", "TX-2")]
    [InlineData(IsolationLevel.ReadCommitted)]
    [InlineData(IsolationLevel.RepeatableRead)]
    [InlineData(IsolationLevel.Serializable)]
    public async Task BeginTransactionAsync_uses_the_requested_isolation_level(IsolationLevel level)
    {
        await using var db = Fixture.Write();

        await using var tx = await db.BeginTransactionAsync(level, Ct);

        Assert.Equal(level, tx.DbTransaction.IsolationLevel);
        Assert.Equal(0, await db.PlainRows.CountAsync(r => r.Id == -1, Ct));
        await tx.CommitAsync(Ct);
    }

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Raw_ado_commands_on_the_transaction_connection_see_uncommitted_writes()
    {
        var name = Unique("tx-raw");
        await using var db = Fixture.Write();
        await using var tx = await db.BeginTransactionAsync(cancellationToken: Ct);

        await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);

        Assert.Equal(1L, await CountInAsync(tx.DbTransaction.Connection!, tx.DbTransaction, CountSql(name)));
        await tx.RollbackAsync(Ct);
        Assert.Equal(0L, await RawCountAsync(name));
    }

    // ------------------------------------------------------------------ TX-3

    [Fact]
    [Trait("Requirement", "TX-3")]
    public async Task A_second_operation_while_a_query_streams_in_a_transaction_throws()
    {
        await using var db = Fixture.Shop();
        await using var tx = await db.BeginTransactionAsync(cancellationToken: Ct);
        await using var enumerator = db.Orders.AsAsyncEnumerable().GetAsyncEnumerator(Ct);
        Assert.True(await enumerator.MoveNextAsync());

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Customers.CountAsync(Ct));

        Assert.Contains("transaction", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Requirement", "TX-3")]
    public async Task Parallel_operations_in_a_transaction_throw_and_work_again_after_it_ends()
    {
        await using var db = Fixture.Shop();

        await using (var tx = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            // Keep a streaming query open so every following operation certainly overlaps it.
            var streamed = 0;
            await using (var stream = db.Orders.OrderBy(o => o.Id).AsAsyncEnumerable().GetAsyncEnumerator(Ct))
            {
                Assert.True(await stream.MoveNextAsync());
                streamed++;

                var outcome = await Task.WhenAll(Enumerable.Range(1, 5).Select(async i =>
                {
                    try
                    {
                        await db.Orders.Where(o => o.Id == i).ToListAsync(Ct);
                        return null;
                    }
                    catch (Exception ex)
                    {
                        return ex;
                    }
                }));

                Assert.All(outcome, e => Assert.IsType<InvalidOperationException>(e, exactMatch: false));
                Assert.All(outcome, e => Assert.Contains("transaction", e!.Message, StringComparison.OrdinalIgnoreCase));

                while (await stream.MoveNextAsync())
                {
                    streamed++;
                }
            }

            // The rejected operations did not break the stream or the transaction.
            Assert.Equal(7, streamed);
            Assert.Equal(5, await db.Customers.CountAsync(Ct));
            await tx.CommitAsync(Ct);
        }

        Assert.Null(db.CurrentTransaction);
        var counts = await Task.WhenAll(Enumerable.Range(1, 10).Select(i => db.Orders.CountAsync(o => o.Id == (i % 7) + 1, Ct)));
        Assert.All(counts, c => Assert.Equal(1, c));
    }

    [Fact]
    [Trait("Requirement", "TX-3")]
    [Trait("Requirement", "CTX-4")]
    public async Task Without_a_transaction_a_second_operation_may_overlap_an_open_stream()
    {
        await using var db = Fixture.Shop();
        await using var stream = db.Orders.OrderBy(o => o.Id).AsAsyncEnumerable().GetAsyncEnumerator(Ct);
        Assert.True(await stream.MoveNextAsync());

        var customers = await db.Customers.CountAsync(Ct);
        var streamed = 1;
        while (await stream.MoveNextAsync())
        {
            streamed++;
        }

        Assert.Equal((5, 7), (customers, streamed));
    }

    // ------------------------------------------------------------------ TX-4

    [Fact]
    [Trait("Requirement", "TX-4")]
    public async Task UseTransaction_shares_an_external_connection_and_transaction_both_ways()
    {
        var name = Unique("ext");
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var db = Fixture.Write();
        db.UseTransaction(transaction);

        await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = $"INSERT INTO {Fixture.Q("PlainRows")} ({Fixture.Q("Name")}, {Fixture.Q("Counter")}) VALUES ('{name}', 2)";
            await insert.ExecuteNonQueryAsync(Ct);
        }

        Assert.Equal(2L, await CountInAsync(connection, transaction, CountSql(name)));
        Assert.Equal(2, await db.PlainRows.CountAsync(r => r.Name == name, Ct));

        await transaction.RollbackAsync(Ct);
        db.UseTransaction(null);

        Assert.Equal(ConnectionState.Open, connection.State);
        Assert.Equal(0, await db.PlainRows.CountAsync(r => r.Name == name, Ct));
    }

    [Fact]
    [Trait("Requirement", "TX-4")]
    [Trait("Requirement", "CTX-5")]
    public async Task An_existing_open_connection_is_used_and_left_open()
    {
        var name = Unique("conn-open");
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var options = new MicroContextOptionsBuilder<WriteDb>();
        Fixture.UseConnection(options, connection);

        await using (var db = new WriteDb(options.Options))
        {
            db.UseTransaction(transaction);
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);
        }

        Assert.Equal(ConnectionState.Open, connection.State);
        Assert.Equal(1L, await CountInAsync(connection, transaction, CountSql(name)));
        await transaction.RollbackAsync(Ct);
        Assert.Equal(0L, await RawCountAsync(name));
    }

    [Fact]
    [Trait("Requirement", "TX-4")]
    [Trait("Requirement", "CTX-5")]
    public async Task An_existing_closed_connection_is_opened_for_the_operation_and_closed_again()
    {
        await using var connection = Fixture.CreateConnection();
        var options = new MicroContextOptionsBuilder<ShopDb>();
        Fixture.UseConnection(options, connection);

        await using (var db = new ShopDb(options.Options))
        {
            Assert.Equal(7, await db.Orders.CountAsync(Ct));
            Assert.Equal(ConnectionState.Closed, connection.State);
            Assert.Equal(5, await db.Customers.CountAsync(Ct));
        }

        Assert.Equal(ConnectionState.Closed, connection.State);
        await connection.OpenAsync(Ct);
        Assert.Equal(ConnectionState.Open, connection.State);
    }

    [Fact]
    [Trait("Requirement", "TX-4")]
    public async Task BeginTransactionAsync_on_a_user_connection_and_raw_ado_share_it()
    {
        var name = Unique("conn-tx");
        await using var connection = Fixture.CreateConnection();
        var options = new MicroContextOptionsBuilder<WriteDb>();
        Fixture.UseConnection(options, connection);
        await using var db = new WriteDb(options.Options);

        await using (var tx = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            Assert.Same(connection, tx.DbTransaction.Connection);
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);
            Assert.Equal(1L, await CountInAsync(connection, tx.DbTransaction, CountSql(name)));
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(1L, await RawCountAsync(name));
    }

    // ------------------------------------------------------------------ TX-5

    [Fact]
    [Trait("Requirement", "TX-5")]
    public async Task Ambient_TransactionScope_without_complete_rolls_back()
    {
        var name = Unique("scope-rb");
        await using var db = Fixture.Write();

        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);
        }

        Assert.Equal(0L, await RawCountAsync(name));
    }

    [Fact]
    [Trait("Requirement", "TX-5")]
    public async Task Ambient_TransactionScope_with_complete_commits()
    {
        var name = Unique("scope-ok");
        await using var db = Fixture.Write();

        using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);
            scope.Complete();
        }

        Assert.Equal(1L, await RawCountAsync(name));
    }

    [Fact]
    [Trait("Requirement", "TX-5")]
    public async Task Several_operations_in_one_TransactionScope_roll_back_together()
    {
        var name = Unique("scope-multi");
        await using var db = Fixture.Write();

        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 1 }, Ct);
            await db.PlainRows.InsertAsync(new PlainRow { Name = name, Counter = 2 }, Ct);
            Assert.Equal(2, await db.PlainRows.CountAsync(r => r.Name == name, Ct));
        }

        Assert.Equal(0L, await RawCountAsync(name));
    }
}

[Collection(PostgreSqlSpecCollection.Name)]
public sealed class PostgreSqlTxSpecTests(PostgreSqlSpecFixture fixture) : TxSpecTests(fixture);

[Collection(SqlServerSpecCollection.Name)]
public sealed class SqlServerTxSpecTests(SqlServerSpecFixture fixture) : TxSpecTests(fixture);
