using System.Data.Common;
using System.Transactions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-2 follow-up: when a failed query, ExecuteUpdate or ExecuteDelete aborts the transaction of a TransactionScope (on
/// PostgreSQL any failed command; on SQL Server errors such as a failed conversion), the scope is rolled back, so
/// completing it throws instead of committing nothing silently, and later operations in the scope fail instead of running
/// outside any transaction (SQL Server). A failure that did not abort the transaction leaves the scope alone.
/// </summary>
public abstract class TxFixScopeAbortTests(TxFixFixture fixture) : TxFixTestBase(fixture)
{
    protected static TransactionScope Scope() => new(TransactionScopeAsyncFlowOption.Enabled);

    [Fact]
    public async Task A_client_side_failure_in_a_scope_does_not_roll_it_back()
    {
        var p = Unique("abort-client");
        await using var db = Fixture.Db();
        using (var scope = Scope())
        {
            await db.TxFixItems.InsertRangeAsync([Item(p + "a"), Item(p + "b")], Ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.TxFixItems.Where(i => i.Name.StartsWith(p)).SingleAsync(Ct));
            Assert.Throws<InvalidOperationException>(() => db.TxFixItems.Where(i => i.Name.StartsWith(p)).Single());
            scope.Complete();
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }
}

[Collection(PostgreSqlTxFixCollection.Name)]
public sealed class PostgreSqlTxFixScopeAbortTests(PostgreSqlTxFixFixture fixture) : TxFixScopeAbortTests(fixture)
{
    [Fact]
    public async Task A_failed_query_in_a_scope_makes_completing_it_throw()
    {
        var p = Unique("abort-query");
        await using var db = Fixture.Db();
        var error = await Assert.ThrowsAsync<TransactionAbortedException>(async () =>
        {
            using var scope = Scope();
            await db.TxFixItems.InsertAsync(Item(p + "a", 0), Ct);
            await Assert.ThrowsAnyAsync<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => 10 / i.Counter).ToListAsync(Ct));
            scope.Complete();
        });

        Assert.Contains("EF Micro", error.InnerException?.Message);
        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_failed_synchronous_query_in_a_scope_makes_completing_it_throw()
    {
        var p = Unique("abort-sync");
        await using var db = Fixture.Db();
        await Assert.ThrowsAsync<TransactionAbortedException>(async () =>
        {
            using var scope = Scope();
            await db.TxFixItems.InsertAsync(Item(p + "a", 0), Ct);
            Assert.ThrowsAny<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => 10 / i.Counter).ToList());
            scope.Complete();
        });

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_failed_ExecuteUpdate_in_a_scope_makes_completing_it_throw()
    {
        var p = Unique("abort-exec");
        await using var db = Fixture.Db();
        await Assert.ThrowsAsync<TransactionAbortedException>(async () =>
        {
            using var scope = Scope();
            await db.TxFixItems.InsertAsync(Item(p + "a", 0), Ct);
            await Assert.ThrowsAnyAsync<Exception>(() => db.TxFixItems.Where(i => i.Name == p + "a")
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Counter, i => 10 / i.Counter), Ct));
            scope.Complete();
        });

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_failed_query_on_an_open_enlisted_user_connection_makes_completing_the_scope_throw()
    {
        var p = Unique("abort-user");
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var db = Fixture.DbWithConnection(connection);
        await Assert.ThrowsAsync<TransactionAbortedException>(async () =>
        {
            using var scope = Scope();
            await db.TxFixItems.InsertAsync(Item(p + "a", 0), Ct);
            await Assert.ThrowsAnyAsync<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => 10 / i.Counter).ToListAsync(Ct));
            scope.Complete();
        });

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }
}

[Collection(SqlServerTxFixCollection.Name)]
public sealed class SqlServerTxFixScopeAbortTests(SqlServerTxFixFixture fixture) : TxFixScopeAbortTests(fixture)
{
    [Fact]
    public async Task A_failed_query_that_leaves_the_transaction_usable_keeps_the_scope()
    {
        // Divide by zero ends the statement only.
        var p = Unique("ss-query-ok");
        await using var db = Fixture.Db();
        using (var scope = Scope())
        {
            await db.TxFixItems.InsertAsync(Item(p + "a", 0), Ct);
            await Assert.ThrowsAnyAsync<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => 10 / i.Counter).ToListAsync(Ct));
            Assert.ThrowsAny<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => 10 / i.Counter).ToList());
            await db.TxFixItems.InsertAsync(Item(p + "b"), Ct);
            scope.Complete();
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_failed_ExecuteUpdate_or_ExecuteDelete_that_leaves_the_transaction_usable_keeps_the_scope()
    {
        var p = Unique("ss-exec-ok");
        await using var db = Fixture.Db();
        using (var scope = Scope())
        {
            await db.TxFixItems.InsertRangeAsync([Item(p + "a", 0), Item(p + "b", 1)], Ct);
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.Where(i => i.Name.StartsWith(p))
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Counter, i => 10 / i.Counter), Ct));
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.Where(i => i.Name.StartsWith(p) && 10 / i.Counter == 10).ExecuteDeleteAsync(Ct));
            Assert.Equal(1, await db.TxFixItems.Where(i => i.Name == p + "b").ExecuteUpdateAsync(s => s.SetProperty(i => i.Counter, 2), Ct));
            scope.Complete();
        }

        Assert.Equal(2, await Fixture.CountItemsAsync(p));
        Assert.Equal(1, await Fixture.CountAsync($"SELECT COUNT(*) FROM [TxFixItems] WHERE [Name] LIKE '{p}%' AND [Counter] = 2"));
    }

    [Fact]
    public async Task A_query_error_that_rolls_back_the_transaction_makes_completing_the_scope_throw()
    {
        // A failed conversion rolls back the whole SQL Server transaction. Without EF Micro rolling back the scope, the
        // next write in the scope ran without a transaction and was kept although completing the scope threw.
        var p = Unique("ss-query-abort");
        await using var db = Fixture.Db();
        var error = await Assert.ThrowsAsync<TransactionAbortedException>(async () =>
        {
            using var scope = Scope();
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await Assert.ThrowsAnyAsync<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => Convert.ToInt32(i.Name)).ToListAsync(Ct));
            await Assert.ThrowsAnyAsync<TransactionException>(() => db.TxFixItems.InsertAsync(Item(p + "b"), Ct));
            scope.Complete();
        });

        Assert.Contains("EF Micro", error.InnerException?.Message);
        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_synchronous_query_error_that_rolls_back_the_transaction_makes_completing_the_scope_throw()
    {
        var p = Unique("ss-sync-abort");
        await using var db = Fixture.Db();
        await Assert.ThrowsAsync<TransactionAbortedException>(async () =>
        {
            using var scope = Scope();
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            Assert.ThrowsAny<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => Convert.ToInt32(i.Name)).ToList());
            scope.Complete();
        });

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task An_ExecuteUpdate_error_that_rolls_back_the_transaction_makes_completing_the_scope_throw()
    {
        var p = Unique("ss-exec-abort");
        await using var db = Fixture.Db();
        await Assert.ThrowsAsync<TransactionAbortedException>(async () =>
        {
            using var scope = Scope();
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.TxFixItems.Where(i => i.Name == p + "a")
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Counter, i => Convert.ToInt32(i.Name)), Ct));
            scope.Complete();
        });

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }

    [Fact]
    public async Task A_query_error_that_rolls_back_the_transaction_on_an_open_enlisted_user_connection_makes_completing_the_scope_throw()
    {
        var p = Unique("ss-user-abort");
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var db = Fixture.DbWithConnection(connection);
        await Assert.ThrowsAsync<TransactionAbortedException>(async () =>
        {
            using var scope = Scope();
            await db.TxFixItems.InsertAsync(Item(p + "a"), Ct);
            await Assert.ThrowsAnyAsync<DbException>(() => db.TxFixItems.Where(i => i.Name == p + "a").Select(i => Convert.ToInt32(i.Name)).ToListAsync(Ct));
            scope.Complete();
        });

        Assert.Equal(0, await Fixture.CountItemsAsync(p));
    }
}
