using System.Data.Common;
using System.Transactions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>
/// W-2 follow-up: when a failed query, ExecuteUpdate or ExecuteDelete aborts the PostgreSQL transaction of a
/// TransactionScope, the scope is rolled back, so completing it throws instead of committing nothing silently. A failure
/// that did not abort the transaction leaves the scope alone.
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
public sealed class SqlServerTxFixScopeAbortTests(SqlServerTxFixFixture fixture) : TxFixScopeAbortTests(fixture);
