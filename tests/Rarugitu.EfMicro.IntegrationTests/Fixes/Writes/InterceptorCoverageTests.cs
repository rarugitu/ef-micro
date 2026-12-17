using System.Collections.Concurrent;
using System.Data.Common;
using Rarugitu.EfMicro.Diagnostics;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>Records every interceptor call (A-3).</summary>
public sealed class WfxRecordingInterceptor : IMicroCommandInterceptor
{
    public ConcurrentQueue<(string Hook, string Operation, string? Table, string CommandText, int Rows)> Calls { get; } = new();

    /// <summary>When set, prepended to every command text before execution (proves the hook runs first).</summary>
    public string? Prefix { get; set; }

    public void CommandExecuting(DbCommand command, MicroCommandEventData eventData) => Executing("Executing", command, eventData);

    public void CommandExecuted(DbCommand command, MicroCommandEventData eventData)
        => Calls.Enqueue(("Executed", eventData.Operation, eventData.TableName, command.CommandText, eventData.RowsAffected));

    public void CommandFailed(DbCommand command, MicroCommandEventData eventData)
        => Calls.Enqueue(("Failed", eventData.Operation, eventData.TableName, command.CommandText, 0));

    public ValueTask CommandExecutingAsync(DbCommand command, MicroCommandEventData eventData, CancellationToken cancellationToken)
    {
        Executing("ExecutingAsync", command, eventData);
        return default;
    }

    private void Executing(string hook, DbCommand command, MicroCommandEventData eventData)
    {
        if (Prefix is not null)
        {
            command.CommandText = Prefix + command.CommandText;
        }

        Calls.Enqueue((hook, eventData.Operation, eventData.TableName, command.CommandText, 0));
    }

    public string[] Hooks() => [.. Calls.Select(c => c.Hook + " " + c.Operation)];
}

/// <summary>A-3: IMicroCommandInterceptor fires for every command EF Micro executes (DIA-4).</summary>
public abstract class InterceptorCoverageTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    private async Task<(string Name, int CustomerId)> SeedAsync()
    {
        var name = Unique("icpt");
        await using var db = Fixture.Context();
        var customer = new WfxCustomer { Name = name };
        await db.WfxCustomers.InsertAsync(customer, Ct);
        await db.WfxOrders.InsertRangeAsync([new WfxOrder { CustomerId = customer.Id, Total = 1, Batch = name }, new WfxOrder { CustomerId = customer.Id, Total = 2, Batch = name }], Ct);
        return (name, customer.Id);
    }

    [Fact]
    public async Task Async_queries_FindAsync_and_scalar_queries_are_intercepted()
    {
        var (name, id) = await SeedAsync();
        var interceptor = new WfxRecordingInterceptor();
        await using var db = Fixture.Context(o => o.AddInterceptors(interceptor));

        Assert.Equal(2, (await db.WfxOrders.Where(o => o.Batch == name).ToListAsync(Ct)).Count);
        Assert.NotNull(await db.WfxCustomers.FindAsync([id], Ct));
        Assert.Equal(2, await db.WfxOrders.CountAsync(o => o.Batch == name, Ct));
        await foreach (var _ in db.WfxOrders.Where(o => o.Batch == name).AsAsyncEnumerable().WithCancellation(Ct))
        {
        }

        Assert.Equal(
            [
                "ExecutingAsync SELECT", "Executed SELECT",
                "ExecutingAsync SELECT", "Executed SELECT",
                "ExecutingAsync SELECT", "Executed SELECT",
                "ExecutingAsync SELECT", "Executed SELECT",
            ],
            interceptor.Hooks());
        var rows = interceptor.Calls.Where(c => c.Hook == "Executed").Select(c => c.Rows).ToArray();
        Assert.Equal([2, 1, 1, 2], rows);
    }

    [Fact]
    public async Task Sync_queries_are_intercepted()
    {
        var (name, _) = await SeedAsync();
        var interceptor = new WfxRecordingInterceptor();
        await using var db = Fixture.Context(o => o.AddInterceptors(interceptor));

        Assert.Equal(2, db.WfxOrders.Where(o => o.Batch == name).ToList().Count);
        Assert.Equal(1, db.WfxOrders.Where(o => o.Batch == name && o.Total == 1).Count());

        Assert.Equal(["Executing SELECT", "Executed SELECT", "Executing SELECT", "Executed SELECT"], interceptor.Hooks());
    }

    [Fact]
    public async Task Each_statement_of_a_split_query_is_intercepted()
    {
        var (name, _) = await SeedAsync();
        var interceptor = new WfxRecordingInterceptor();
        await using var db = Fixture.Context(o => o.AddInterceptors(interceptor));

        var customers = await db.WfxCustomers.Where(c => c.Name == name).Include(c => c.Orders).AsSplitQuery().ToListAsync(Ct);

        Assert.Equal(2, Assert.Single(customers).Orders.Count);
        Assert.Equal(["ExecutingAsync SELECT", "Executed SELECT", "ExecutingAsync SELECT", "Executed SELECT"], interceptor.Hooks());
        Assert.Equal([1, 2], interceptor.Calls.Where(c => c.Hook == "Executed").Select(c => c.Rows).ToArray());
    }

    [Fact]
    public async Task ExecuteUpdate_and_ExecuteDelete_are_intercepted_with_their_operation_table_and_row_count()
    {
        var (name, _) = await SeedAsync();
        var interceptor = new WfxRecordingInterceptor();
        await using var db = Fixture.Context(o => o.AddInterceptors(interceptor));

        Assert.Equal(2, await db.WfxOrders.Where(o => o.Batch == name).ExecuteUpdateAsync(s => s.SetProperty(o => o.Note, "n"), Ct));
        Assert.Equal(2, await db.WfxOrders.Where(o => o.Batch == name).ExecuteDeleteAsync(Ct));

        Assert.Equal(
            [
                ("ExecutingAsync", "UPDATE", "WfxOrders", 0),
                ("Executed", "UPDATE", "WfxOrders", 2),
                ("ExecutingAsync", "DELETE", "WfxOrders", 0),
                ("Executed", "DELETE", "WfxOrders", 2),
            ],
            interceptor.Calls.Select(c => (c.Hook, c.Operation, c.Table, c.Rows)).ToArray());
    }

    [Fact]
    public async Task Failed_queries_and_set_based_writes_call_the_failed_hook()
    {
        var (name, customerId) = await SeedAsync();
        var interceptor = new WfxRecordingInterceptor();
        await using var db = Fixture.Context(o => o.AddInterceptors(interceptor));

        await Assert.ThrowsAsync<MicroUpdateException>(() => db.WfxCustomers.Where(c => c.Id == customerId).ExecuteDeleteAsync(Ct));
        interceptor.Prefix = "this is not sql ";
        await Assert.ThrowsAnyAsync<DbException>(() => db.WfxOrders.Where(o => o.Batch == name).ToListAsync(Ct));

        Assert.Equal(["ExecutingAsync DELETE", "Failed DELETE", "ExecutingAsync SELECT", "Failed SELECT"], interceptor.Hooks());
    }

    [Fact]
    public async Task The_executing_hook_runs_before_execution_and_can_change_the_command()
    {
        var (name, _) = await SeedAsync();
        var interceptor = new WfxRecordingInterceptor { Prefix = "-- intercepted\n" };
        await using var db = Fixture.Context(o => o.AddInterceptors(interceptor));

        Assert.Equal(2, (await db.WfxOrders.Where(o => o.Batch == name).ToListAsync(Ct)).Count);
        Assert.Equal(2, await db.WfxOrders.Where(o => o.Batch == name).ExecuteDeleteAsync(Ct));

        Assert.All(interceptor.Calls.Where(c => c.Hook == "Executed"), c => Assert.StartsWith("-- intercepted\n", c.CommandText, StringComparison.Ordinal));
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlInterceptorCoverageTests(PostgreSqlWritesFixFixture fixture) : InterceptorCoverageTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerInterceptorCoverageTests(SqlServerWritesFixFixture fixture) : InterceptorCoverageTests(fixture);
