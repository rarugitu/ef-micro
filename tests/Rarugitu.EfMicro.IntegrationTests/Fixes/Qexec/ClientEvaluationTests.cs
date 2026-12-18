using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexec;

#pragma warning disable EFM1012 // deliberate: these queries show what happens at run time

/// <summary>
/// QRY-8: a query that needs client code throws before anything is sent to the database. Where the query or the context
/// allows it, the code runs and a warning says for how many rows.
/// </summary>
public abstract class ClientEvaluationTests(QexecFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Shout(string text) => text + "!";

    private static string Shout(int value) => value + "!";

    private static string Join(string a, object b, int c) => a + b + c;

    private sealed record Label(string Text);

    [Fact]
    public async Task Without_permission_nothing_is_sent_to_the_database()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.Shop(loggerFactory);
        var query = db.QxCustomers.OrderBy(c => c.Id).Select(c => new { c.Id, Name = Shout(c.Name) });

        InvalidOperationException[] errors =
        [
            await Assert.ThrowsAsync<InvalidOperationException>(() => query.ToListAsync(Ct)),
            await Assert.ThrowsAsync<InvalidOperationException>(() => query.FirstAsync(Ct)),
            await Assert.ThrowsAsync<InvalidOperationException>(() => query.AsSplitQuery().ToListAsync(Ct)),
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await foreach (var _ in query.AsAsyncEnumerable().WithCancellation(Ct))
                {
                }
            }),
            Assert.Throws<InvalidOperationException>(() => query.ToList()),
            Assert.Throws<InvalidOperationException>(() => query.First()),
            Assert.Throws<InvalidOperationException>(() => query.ToQueryString()),
        ];

        Assert.All(errors, e => Assert.Contains("the method 'ClientEvaluationTests.Shout' has no SQL translation", e.Message, StringComparison.Ordinal));
        Assert.Empty(logs.Messages);
    }

    [Fact]
    public async Task Contexts_that_allow_it_and_contexts_that_do_not_share_the_plan()
    {
        await using var strict = fixture.Shop();
        await using var relaxed = fixture.Shop(configure: o => o.AllowClientEvaluation());
        Task<List<string>> Names(QxShopDb db) => db.QxCustomers.Where(c => c.Id < 3).OrderBy(c => c.Id).Select(c => Shout(c.Name)).ToListAsync(Ct);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(["Ada!", "Bob!"], await Names(relaxed));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Names(strict));
        }
    }

    [Fact]
    public async Task A_warning_says_how_many_rows_client_code_ran_for()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.Shop(loggerFactory);

        _ = await db.QxCustomers.AllowClientEvaluation().Select(c => new { c.Id, A = Shout(c.Name), B = Shout(c.Tier) }).ToListAsync(Ct);

        var warning = Assert.Single(logs.Messages, m => m.EventId.Id == MicroEventId.ClientEvaluationWarning.Id);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.StartsWith(
            "Client evaluation: the database returned 4 row(s), and this code ran on the client for them because it has no SQL translation: 'Shout(q.Name)', 'Shout(q.Tier)'.",
            warning.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_warning_shows_no_values()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.Shop(loggerFactory);

        var names = await db.QxCustomers.AllowClientEvaluation().Where(c => c.Id == 1).Select(c => Join(c.Name + "secret", "secret", 5)).ToListAsync(Ct);

        Assert.Equal(["Adasecretsecret5"], names);
        var warning = Assert.Single(logs.Messages, m => m.EventId.Id == MicroEventId.ClientEvaluationWarning.Id);
        Assert.Contains(": 'Join(\"q\".\"Name\" || '?', '?', 5)'.", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Messages, m => m.Message.Contains("secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Choosing_between_objects_needs_no_permission()
    {
        await using var db = fixture.Shop();
        var known = new Label("known");

        var labels = await db.QxCustomers.OrderBy(c => c.Id).Select(c => new { A = c.Id < 3 ? known : null, B = c.Id < 3 ? null : new Label("new") }).ToListAsync(Ct);

        Assert.Equal([known, known, null, null], labels.Select(l => l.A));
        Assert.Equal([null, null, new Label("new"), new Label("new")], labels.Select(l => l.B));
    }

    [Fact]
    public async Task Every_way_to_run_a_query_warns()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.Shop(loggerFactory, o => o.AllowClientEvaluation());

        _ = db.QxCustomers.Select(c => new { A = Shout(c.Name) }).ToList();
        _ = await db.QxCustomers.Select(c => new { B = Shout(c.Name) }).ToListAsync(Ct);
        _ = await db.QxCustomers.OrderBy(c => c.Id).Select(c => new { C = Shout(c.Name) }).FirstAsync(Ct);
        await foreach (var _ in db.QxCustomers.Select(c => new { D = Shout(c.Name) }).AsAsyncEnumerable().WithCancellation(Ct))
        {
        }

        // Split queries count the rows of every statement: 4 customers and their 6 orders.
        _ = db.QxCustomers.AsSplitQuery().Select(c => new { E = c.Orders.Select(o => Shout(o.Qty)).ToList() }).ToList();
        _ = await db.QxCustomers.AsSplitQuery().Select(c => new { F = c.Orders.Select(o => Shout(o.Qty)).ToList() }).ToListAsync(Ct);

        Assert.Equal([4, 4, 1, 4, 10, 10], WarnedRows(logs));
    }

    [Fact]
    public async Task The_warning_repeats_only_when_the_rows_grow_tenfold()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        async Task Run(ILoggerFactory factory, int max)
        {
            await using var db = fixture.Shop(factory);
            _ = await (from c in db.QxCustomers.AllowClientEvaluation() from o in db.QxOrders where (c.Id * 1000) + o.Id <= max select Shout(c.Name)).ToListAsync(Ct);
        }

        foreach (var max in new[] { 0, 1100, 1100, 1302, 5000, 5000, 1100 }) // 0, 1, 1, 6, 24, 24 and 1 rows
        {
            await Run(loggerFactory, max);
        }

        Assert.Equal([1, 24], WarnedRows(logs));

        var otherLogs = new CapturingLoggerProvider();
        using var otherFactory = LoggerFactory.Create(b => b.AddProvider(otherLogs));
        await Run(otherFactory, 1302);
        Assert.Equal([6], WarnedRows(otherLogs));
    }

    [Fact]
    public async Task Queries_without_client_code_do_not_warn()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.Shop(loggerFactory, o => o.AllowClientEvaluation());

        _ = await db.QxCustomers.Select(c => new { c.Id, Name = c.Name.ToUpper(), Orders = c.Orders.Select(o => o.Qty).ToList() }).ToListAsync(Ct);
        _ = await db.QxCustomers.Select(c => new { c.Id, Name = Shout(c.Name) }).Select(c => c.Id).ToListAsync(Ct);
        _ = await db.QxCustomers.Select(c => Shout(c.Name)).CountAsync(Ct);

        Assert.Empty(WarnedRows(logs));
    }

    private static int[] WarnedRows(CapturingLoggerProvider logs)
        => [.. logs.Messages.Where(m => m.EventId.Id == MicroEventId.ClientEvaluationWarning.Id).Select(m => int.Parse(m.Message.Split("returned ")[1].Split(' ')[0]))];
}

[Collection(PostgreSqlQexecCollection.Name)]
public sealed class PostgreSqlClientEvaluationTests(PostgreSqlQexecFixture fixture) : ClientEvaluationTests(fixture);

[Collection(SqlServerQexecCollection.Name)]
public sealed class SqlServerClientEvaluationTests(SqlServerQexecFixture fixture) : ClientEvaluationTests(fixture);
