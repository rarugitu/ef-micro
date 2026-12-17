using System.Data.Common;
using System.Transactions;
using Rarugitu.EfMicro.Tests.Fixes.Writes;

namespace Rarugitu.EfMicro.Tests.Fixes.Tx;

/// <summary>
/// W-2 follow-up (SQL Server, TransactionScope): InsertRangeAsync on an enlisted connection runs inside a
/// <c>SAVE TRANSACTION</c> savepoint. When SQL Server refuses the savepoint (a distributed transaction, which needs
/// MSDTC and cannot run in the integration tests), a failed range rolls the scope back instead.
/// </summary>
public sealed class TxFixScopeRangeTests
{
    private const string Save = "SAVE TRANSACTION [__EFMicroSavepoint];";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TransactionScope Scope() => new(TransactionScopeAsyncFlowOption.Enabled);

    private static WritesUnitPlain[] Range() => [new() { Name = "a" }, new() { Name = "b" }];

    [Fact]
    public async Task A_range_in_a_scope_runs_inside_a_savepoint_that_is_never_released()
    {
        var connection = new WritesFakeConnection { Reader = _ => WritesFakeConnection.Rows([1], [2]) };
        await connection.OpenAsync(Ct);
        await using var db = WritesUnitContext.Create(connection, sqlServer: true);
        using (var scope = Scope())
        {
            await db.Plain.InsertRangeAsync(Range(), Ct);
            scope.Complete();
        }

        Assert.Equal(["NonQuery", "Reader"], connection.Executed.Select(e => e.Method));
        Assert.Equal(Save, connection.Executed[0].CommandText);
    }

    [Fact]
    public async Task A_failed_range_in_a_scope_rolls_back_to_its_savepoint_and_leaves_the_scope_usable()
    {
        var connection = new WritesFakeConnection { Reader = _ => throw new FakeDbException("duplicate") };
        await connection.OpenAsync(Ct);
        await using var db = WritesUnitContext.Create(connection, sqlServer: true);
        using (var scope = Scope())
        {
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.Plain.InsertRangeAsync(Range(), Ct));
            scope.Complete();
        }

        Assert.Equal("ROLLBACK TRANSACTION [__EFMicroSavepoint];\n", connection.Executed[^1].CommandText);
    }

    [Fact]
    public async Task A_failed_range_without_a_savepoint_rolls_the_scope_back()
    {
        var connection = new WritesFakeConnection
        {
            NonQuery = c => c.CommandText == Save ? throw new FakeDbException("Cannot use SAVE TRANSACTION within a distributed transaction.") : 1,
            Reader = _ => throw new FakeDbException("duplicate"),
        };
        await connection.OpenAsync(Ct);
        await using var db = WritesUnitContext.Create(connection, sqlServer: true);

        var error = Assert.Throws<TransactionAbortedException>(() =>
        {
            using var scope = Scope();
            Assert.ThrowsAsync<MicroUpdateException>(() => db.Plain.InsertRangeAsync(Range(), Ct)).GetAwaiter().GetResult();
            scope.Complete();
        });

        Assert.Contains("savepoint", error.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_successful_range_without_a_savepoint_stays_in_the_scope()
    {
        var connection = new WritesFakeConnection
        {
            NonQuery = c => c.CommandText == Save ? throw new FakeDbException("Cannot use SAVE TRANSACTION within a distributed transaction.") : 1,
            Reader = _ => WritesFakeConnection.Rows([1], [2]),
        };
        await connection.OpenAsync(Ct);
        await using var db = WritesUnitContext.Create(connection, sqlServer: true);
        var range = Range();
        using (var scope = Scope())
        {
            await db.Plain.InsertRangeAsync(range, Ct);
            scope.Complete();
        }

        Assert.Equal([1, 2], range.Select(e => e.Id));
    }

    private sealed class FakeDbException(string message) : DbException(message);
}
