namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-4: disposing a context or its transaction while an operation runs in the transaction never hangs and never touches
/// the busy connection: it throws InvalidOperationException, and the transaction is rolled back (and its connection
/// released) as soon as the operation ends. Commit, rollback and savepoints are guarded like operations (TX-3).
/// </summary>
public abstract class TxFixDisposeTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    private static readonly TimeSpan NoHang = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task DisposeAsync_of_the_context_during_an_insert_throws_and_rolls_back_when_it_ends()
    {
        var p = Unique("w4-ctx");
        var db = Fixture.Db();
        await db.BeginTransactionAsync(cancellationToken: Ct);
        var insert = db.TxFixSlows.InsertAsync(new TxFixSlow { Name = p + "a" }, Ct);
        await Task.Delay(100, Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.DisposeAsync().AsTask().WaitAsync(NoHang, Ct));

        Assert.Contains("still running", error.Message);
        await insert.WaitAsync(NoHang, Ct);
        Assert.Null(db.CurrentTransaction);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => db.TxFixSlows.CountAsync(Ct));
        await db.DisposeAsync();
        Assert.Equal(0, await Fixture.CountSlowsAsync(p));
        await AssertNoSessionIdleInTransactionAsync();
    }

    [Fact]
    public async Task Synchronous_dispose_of_the_context_during_an_insert_throws_and_rolls_back_when_it_ends()
    {
        var p = Unique("w4-sync");
        var db = Fixture.Db();
        await db.BeginTransactionAsync(cancellationToken: Ct);
        var insert = db.TxFixSlows.InsertAsync(new TxFixSlow { Name = p + "a" }, Ct);
        await Task.Delay(100, Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(db.Dispose, Ct).WaitAsync(NoHang, Ct));

        Assert.Contains("still running", error.Message);
        await insert.WaitAsync(NoHang, Ct);
        Assert.Equal(0, await Fixture.CountSlowsAsync(p));
        await AssertNoSessionIdleInTransactionAsync();
    }

    [Fact]
    public async Task Disposing_the_transaction_during_an_insert_throws_and_rolls_back_when_it_ends()
    {
        var p = Unique("w4-tx");
        await using var db = Fixture.Db();
        var tx = await db.BeginTransactionAsync(cancellationToken: Ct);
        var insert = db.TxFixSlows.InsertAsync(new TxFixSlow { Name = p + "a" }, Ct);
        await Task.Delay(100, Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => tx.DisposeAsync().AsTask().WaitAsync(NoHang, Ct));

        // The transaction is no longer the context's; a new one waits for the insert (TX-3), then the context works.
        Assert.Null(db.CurrentTransaction);
        Assert.Contains("TX-3", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.BeginTransactionAsync(cancellationToken: Ct))).Message);
        await insert.WaitAsync(NoHang, Ct);
        await tx.DisposeAsync();
        Assert.Equal(0, await Fixture.CountSlowsAsync(p));
        await db.TxFixItems.InsertAsync(Item(p + "after"), Ct);
        await using (var next = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            await db.TxFixItems.InsertAsync(Item(p + "next"), Ct);
            await next.CommitAsync(Ct);
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
        await AssertNoSessionIdleInTransactionAsync();
    }

    [Fact]
    public async Task Commit_rollback_and_savepoints_during_an_operation_throw_TX3()
    {
        var p = Unique("w4-commit");
        await using var db = Fixture.Db();
        await using var tx = await db.BeginTransactionAsync(cancellationToken: Ct);
        var insert = db.TxFixSlows.InsertAsync(new TxFixSlow { Name = p + "a" }, Ct);
        await Task.Delay(100, Ct);

        Assert.Contains("TX-3", (await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CommitAsync(Ct))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => tx.RollbackAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => tx.CreateSavepointAsync("sp", Ct));

        await insert.WaitAsync(NoHang, Ct);
        await tx.CommitAsync(Ct);
        Assert.Equal(1, await Fixture.CountSlowsAsync(p));
    }

    [Fact]
    public async Task Disposing_the_context_while_a_query_is_enumerated_in_its_transaction_does_not_hang()
    {
        var p = Unique("w4-enum");
        var db = Fixture.Db();
        await db.BeginTransactionAsync(cancellationToken: Ct);
        await db.TxFixItems.InsertRangeAsync([Item(p + "a"), Item(p + "b")], Ct);
        var enumerator = db.TxFixItems.Where(i => i.Name.StartsWith(p)).AsAsyncEnumerable().GetAsyncEnumerator(Ct);
        Assert.True(await enumerator.MoveNextAsync());

        // An enumerator that is never disposed keeps the transaction (and its connection) until it is disposed.
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.DisposeAsync().AsTask().WaitAsync(NoHang, Ct));
        await enumerator.DisposeAsync().AsTask().WaitAsync(NoHang, Ct);

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
        await AssertNoSessionIdleInTransactionAsync();
    }

    [Fact]
    public async Task Disposing_the_context_inside_its_own_enumeration_does_not_deadlock()
    {
        var p = Unique("w4-self");
        var db = Fixture.Db();
        await db.BeginTransactionAsync(cancellationToken: Ct);
        await db.TxFixItems.InsertRangeAsync([Item(p + "a"), Item(p + "b")], Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var unused in db.TxFixItems.Where(i => i.Name.StartsWith(p)).AsAsyncEnumerable().WithCancellation(Ct))
            {
                await db.DisposeAsync().AsTask().WaitAsync(NoHang, Ct);
            }
        });

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
        await AssertNoSessionIdleInTransactionAsync();
    }

    [Fact]
    public async Task Disposing_after_the_operation_ended_rolls_back_without_error()
    {
        var p = Unique("w4-after");
        var db = Fixture.Db();
        await db.BeginTransactionAsync(cancellationToken: Ct);
        await db.TxFixSlows.InsertAsync(new TxFixSlow { Name = p + "a" }, Ct);

        await db.DisposeAsync();

        Assert.Equal(0, await Fixture.CountSlowsAsync(p));
    }

    /// <summary>PostgreSQL only: no session of the test database is left idle in a transaction.</summary>
    protected virtual Task AssertNoSessionIdleInTransactionAsync() => Task.CompletedTask;
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixDisposeTests(PostgreSqlTxFixFixture fixture) : TxFixDisposeTests(fixture)
{
    protected override async Task AssertNoSessionIdleInTransactionAsync()
        => Assert.Equal(0, await Fixture.CountAsync("SELECT COUNT(*) FROM pg_stat_activity WHERE state LIKE 'idle in transaction%' AND pid <> pg_backend_pid()"));
}

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixDisposeTests(SqlServerTxFixFixture fixture) : TxFixDisposeTests(fixture);
