using System.Data.Common;
using Microsoft.Extensions.Logging;
using Npgsql;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-2 follow-up: on PostgreSQL, CommitAsync checks that the transaction was not aborted (a <c>SELECT 1</c> before
/// <c>COMMIT</c>) only when it may be: after a command in it failed without a savepoint undoing it, or when other code
/// could use it. A transaction with only EF Micro's own successful commands commits in one round trip. Npgsql's command
/// log shows which statements reached the server.
/// </summary>
[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class TxFixCommitProbeTests(PostgreSqlTxFixFixture fixture) : TxFixTestBase(fixture), IAsyncDisposable
{
    private const string Probe = "SELECT 1";

    private readonly CapturingLoggerProvider _npgsqlLog = new();
    private NpgsqlDataSource? _dataSource;

    private NpgsqlDataSource DataSource
        => _dataSource ??= new NpgsqlDataSourceBuilder(Fixture.ConnectionString)
            .UseLoggerFactory(LoggerFactory.Create(b => b.AddProvider(_npgsqlLog).SetMinimumLevel(LogLevel.Trace)))
            .Build();

    [Fact]
    public async Task A_transaction_with_only_successful_commands_commits_without_the_probe()
    {
        var p = Unique("probe-happy");
        await using var db = Db();
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            var item = Item(p + "a");
            await db.TxFixItems.InsertAsync(item, Ct);
            await db.TxFixItems.InsertRangeAsync([Item(p + "b"), Item(p + "c")], Ct);
            item.Counter = 5;
            await db.TxFixItems.UpdateAsync(item, Ct);
            Assert.Equal(3, await db.TxFixItems.CountAsync(i => i.Name.StartsWith(p), Ct));
            Assert.Equal(3, (await db.TxFixItems.Where(i => i.Name.StartsWith(p)).ToListAsync(Ct)).Count);
            Assert.NotNull(await db.TxFixItems.FirstOrDefaultAsync(i => i.Name == p + "a", Ct));
            await foreach (var _ in db.TxFixItems.Where(i => i.Name.StartsWith(p)).AsAsyncEnumerable().WithCancellation(Ct))
            {
                break;
            }

            Assert.Single(db.TxFixItems.Where(i => i.Name == p + "b").ToList());
            Assert.Equal(1, await db.TxFixItems.Where(i => i.Name == p + "c").ExecuteDeleteAsync(Ct));

            await tx.CommitAsync(Ct);
        }

        Assert.DoesNotContain(Probe, Statements());
        Assert.Contains(Statements(), s => s.StartsWith("INSERT", StringComparison.Ordinal) || s.Contains("INSERT INTO", StringComparison.Ordinal));
        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_failed_write_undone_by_its_savepoint_does_not_need_the_probe()
    {
        var p = Unique("probe-savepoint");
        await using var db = Db();
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertAsync(Item(p + "a"), Ct));
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.InsertRangeAsync([Item(p + "b"), Item(p + "a")], Ct));
            await db.TxFixItems.InsertAsync(Item(p + "c"), Ct);

            await tx.CommitAsync(Ct);
        }

        Assert.DoesNotContain(Probe, Statements());
        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_raw_command_through_DbTransaction_makes_commit_probe_and_catch_the_abort()
    {
        var p = Unique("probe-raw");
        await using var db = Db();
        var tx = await db.BeginTransactionAsync(Ct);
        await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
        await using (var command = tx.DbTransaction.Connection!.CreateCommand())
        {
            command.Transaction = tx.DbTransaction;
            command.CommandText = "SELECT 1/0";
            await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CommitAsync(Ct));

        Assert.Equal("25P02", Assert.IsType<PostgresException>(error.InnerException).SqlState);
        Assert.Contains(Probe, Statements());
        await tx.DisposeAsync();
        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task Reading_DbTransaction_alone_makes_commit_probe()
    {
        var p = Unique("probe-read");
        await using var db = Db();
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            Assert.NotNull(tx.DbTransaction);
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Contains(Probe, Statements());
        Assert.Equal(1, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_failed_query_makes_commit_probe_and_throw()
    {
        var p = Unique("probe-query");
        await using var db = Db();
        var tx = await db.BeginTransactionAsync(Ct);
        await db.TxFixItems.InsertAsync(Item(p + "a", 0), Ct);
        await Assert.ThrowsAnyAsync<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => 10 / i.Counter).ToListAsync(Ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CommitAsync(Ct));

        Assert.Contains(Probe, Statements());
        await tx.DisposeAsync();
        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_query_failing_after_its_first_row_makes_commit_throw_even_when_enumeration_stopped_early()
    {
        var p = Unique("probe-stream");
        await using var db = Db();
        var tx = await db.BeginTransactionAsync(Ct);
        await db.TxFixItems.InsertRangeAsync([Item(p + "a", 1), Item(p + "b", 0)], Ct);

        // Row a is fine, row b divides by zero: the error arrives after the first row, while the enumerator is open.
        var query = db.TxFixItems.Where(i => i.Name.StartsWith(p)).OrderBy(i => i.Name).Select(i => 10 / i.Counter);
        var failed = false;
        try
        {
            await foreach (var _ in query.AsAsyncEnumerable().WithCancellation(Ct))
            {
                break;
            }
        }
        catch (DbException)
        {
            failed = true;
        }

        if (failed)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CommitAsync(Ct));
            Assert.Equal(0, await Fixture.CountItemsAsync(p));
        }
        else
        {
            // Npgsql did not report the error: the rest of the result was never computed, the transaction is healthy.
            await tx.CommitAsync(Ct);
            Assert.Equal(2, await Fixture.CountItemsAsync(p));
        }

        await tx.DisposeAsync();
    }

    [Fact]
    public async Task A_failed_query_in_a_synchronous_enumeration_makes_commit_throw()
    {
        var p = Unique("probe-sync");
        await using var db = Db();
        var tx = await db.BeginTransactionAsync(Ct);
        await db.TxFixItems.InsertAsync(Item(p + "a", 0), Ct);
        Assert.ThrowsAny<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => 10 / i.Counter).ToList());

        await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CommitAsync(Ct));

        await tx.DisposeAsync();
        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_failed_ExecuteUpdate_makes_commit_throw()
    {
        var p = Unique("probe-exec");
        await using var db = Db();
        var tx = await db.BeginTransactionAsync(Ct);
        await db.TxFixItems.InsertAsync(Item(p + "a", 0), Ct);
        await Assert.ThrowsAnyAsync<Exception>(() => db.TxFixItems.Where(i => i.Name == p + "a").ExecuteUpdateAsync(s => s.SetProperty(i => i.Counter, i => 10 / i.Counter), Ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CommitAsync(Ct));

        await tx.DisposeAsync();
        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_failed_user_savepoint_rollback_makes_commit_throw()
    {
        var p = Unique("probe-sp");
        await using var db = Db();
        var tx = await db.BeginTransactionAsync(Ct);
        await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
        await Assert.ThrowsAnyAsync<DbException>(() => tx.RollbackToSavepointAsync("never_created", Ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CommitAsync(Ct));

        await tx.DisposeAsync();
        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_user_supplied_connection_or_interceptors_make_commit_probe()
    {
        var p = Unique("probe-exposed");
        await using (var connection = DataSource.CreateConnection())
        {
            var builder = new MicroContextOptionsBuilder<TxFixDb>().UseNpgsql(connection);
            await using var db = new TxFixDb(builder.Options);
            await using var tx = await db.BeginTransactionAsync(Ct);
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Single(Statements(), Probe);

        await using (var db = Db(o => o.AddInterceptors(new NoOpInterceptor())))
        {
            await using var tx = await db.BeginTransactionAsync(Ct);
            await db.TxFixItems.InsertAsync(Item(p + "b"), Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(2, Statements().Count(s => s == Probe));
        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    public async ValueTask DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }
    }

    private TxFixDb Db(Action<MicroContextOptionsBuilder<TxFixDb>>? configure = null)
        => Fixture.Db(o =>
        {
            o.UseNpgsql(DataSource);
            configure?.Invoke(o);
        });

    /// <summary>The statements Npgsql logged as executed.</summary>
    private List<string> Statements()
    {
        var statements = new List<string>();
        foreach (var (category, _, _, message) in _npgsqlLog.Messages)
        {
            if (!category.StartsWith("Npgsql.Command", StringComparison.Ordinal))
            {
                continue;
            }

            var colon = message.IndexOf("): ", StringComparison.Ordinal);
            if (colon >= 0)
            {
                statements.Add(message[(colon + 3)..].Trim());
            }
        }

        return statements;
    }

    private sealed class NoOpInterceptor : IMicroCommandInterceptor;
}
