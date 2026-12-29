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

    private static WritesUnitContext Context(Action onExecute)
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
        return WritesUnitContext.Create(connection, sqlServer: true);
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
