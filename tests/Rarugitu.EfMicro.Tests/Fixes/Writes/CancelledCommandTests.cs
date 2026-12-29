using System.Data.Common;
using System.Reflection;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

/// <summary>
/// QRY-5: a command whose token was cancelled throws <see cref="OperationCanceledException"/> whatever the driver
/// throws. SqlClient sometimes reports a cancellation as <see cref="InvalidOperationException"/>, which is also how it
/// reports a transaction that EF Micro does not know about.
/// </summary>
public sealed class CancelledCommandTests
{
    public static TheoryData<string, bool> Operations
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var operation in new[] { "ToList", "First", "Split", "Insert", "InsertRange", "Update", "Delete", "ExecuteUpdate", "ExecuteDelete" })
            {
                data.Add(operation, false);
                data.Add(operation, true);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task A_driver_error_after_cancellation_is_an_OperationCanceledException(string operation, bool databaseError)
    {
        using var cancellation = new CancellationTokenSource();
        Exception driverError = databaseError ? new NpgsqlException("The batch is aborted.") : new InvalidOperationException("Operation cancelled by user.");
        using var db = Context(() =>
        {
            cancellation.Cancel();
            throw driverError;
        });

        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(db, operation, cancellation.Token));

        Assert.Same(driverError, error.InnerException);
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public async Task The_same_error_without_cancellation_still_points_to_UseTransaction()
    {
        using var db = Context(() => throw new InvalidOperationException("The command has no transaction."));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(db, "Update", default));

        Assert.Contains("UseTransaction", error.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> OtherErrors
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var operation in new[] { "ToList", "Insert", "Update", "ExecuteDelete" })
            {
                foreach (var error in new[] { "unique (PostgreSQL)", "timeout (PostgreSQL)", "unique (SQL Server)", "timeout (SQL Server)" })
                {
                    data.Add(operation, error);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(OtherErrors))]
    public async Task An_error_with_another_cause_is_kept_when_the_token_is_cancelled_too(string operation, string kind)
    {
        using var cancellation = new CancellationTokenSource();
        DbException driverError = kind switch
        {
            "unique (PostgreSQL)" => new PostgresException("duplicate key", "ERROR", "ERROR", "23505"),
            "timeout (PostgreSQL)" => new NpgsqlException("Exception while reading from stream", new TimeoutException()),
            "unique (SQL Server)" => SqlError(2627),
            _ => SqlError(-2),
        };
        using var db = Context(
            () =>
            {
                cancellation.Cancel();
                throw driverError;
            },
            sqlServer: driverError is SqlException);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(db, operation, cancellation.Token));

        Assert.Same(driverError, operation == "ToList" ? error : Assert.IsType<MicroUpdateException>(error).InnerException);
    }

    [Fact]
    public async Task A_cancellation_reported_by_SQL_Server_is_an_OperationCanceledException()
    {
        using var cancellation = new CancellationTokenSource();
        using var db = Context(() =>
        {
            cancellation.Cancel();
            throw SqlError(0);
        });

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(db, "ToList", cancellation.Token));
    }

    [Fact]
    public async Task A_cancelled_savepoint_of_a_range_in_a_scope_is_an_OperationCanceledException()
    {
        // The savepoint of a TransactionScope is a command too (SAVE TRANSACTION).
        using var cancellation = new CancellationTokenSource();
        var driverError = SqlError(0);
        using var db = Context(() =>
        {
            cancellation.Cancel();
            throw driverError;
        });

        using var scope = new System.Transactions.TransactionScope(System.Transactions.TransactionScopeAsyncFlowOption.Enabled);
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(db, "InsertRange", cancellation.Token));

        Assert.Same(driverError, error.InnerException);
    }

    /// <summary>SqlClient has no public way to create its exception.</summary>
    private static SqlException SqlError(int number)
    {
        const BindingFlags Internal = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        var errors = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
        var error = typeof(SqlError).GetConstructor(Internal, [typeof(int), typeof(byte), typeof(byte), typeof(string), typeof(string), typeof(string), typeof(int), typeof(Exception)])!
            .Invoke([number, (byte)0, (byte)11, "server", "message", "procedure", 1, null]);
        typeof(SqlErrorCollection).GetMethod("Add", Internal)!.Invoke(errors, [error]);
        return (SqlException)typeof(SqlException).GetMethod("CreateException", Internal, [typeof(SqlErrorCollection), typeof(string)])!.Invoke(null, [errors, "16.0"])!;
    }

    private static WritesUnitContext Context(Action onExecute, bool sqlServer = true)
    {
        // An open connection of the caller, on which SQL Server commands can miss their transaction.
        var connection = new WritesFakeConnection
        {
            NonQuery = _ =>
            {
                onExecute();
                return 0;
            },
            Scalar = _ =>
            {
                onExecute();
                return 0;
            },
            Reader = _ =>
            {
                onExecute();
                return WritesFakeConnection.Rows();
            },
        };
        connection.Open();
        return WritesUnitContext.Create(connection, sqlServer);
    }

    private static Task RunAsync(WritesUnitContext db, string operation, CancellationToken token)
    {
        var entity = new WritesUnitPlain { Id = 1, Name = "a" };
        return operation switch
        {
            "ToList" => db.Plain.ToListAsync(token),
            "First" => db.Plain.FirstAsync(token),
            "Split" => db.Customers.Include(c => c.Orders).AsSplitQuery().ToListAsync(token),
            "Insert" => db.Plain.InsertAsync(entity, token),
            "InsertRange" => db.Plain.InsertRangeAsync([entity, new WritesUnitPlain()], token),
            "Update" => db.Plain.UpdateAsync(entity, token),
            "Delete" => db.Plain.DeleteAsync(entity, token),
            "ExecuteUpdate" => db.Plain.ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, "b"), token),
            _ => db.Plain.ExecuteDeleteAsync(token),
        };
    }
}
