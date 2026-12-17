using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexec;

#pragma warning disable EFM1004 // deliberate: these queries demonstrate the REL-5 runtime warning

/// <summary>
/// G-5: the REL-5 warning for two or more collection Includes in one statement is silenced by AsSingleQuery() (as
/// docs/diagnostics.md says) and logged once per query plan and logger factory, not on every execution.
/// </summary>
public abstract class MultipleCollectionWarningTests(QexecFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static int Warnings(CapturingLoggerProvider logs) => logs.Messages.Count(m => m.EventId.Id == MicroEventId.MultipleCollectionIncludeWarning.Id);

    [Fact]
    public async Task AsSingleQuery_silences_the_warning()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.Shop(loggerFactory);

        var customers = await db.QxCustomers.Include(c => c.Orders).Include(c => c.Notes).AsSingleQuery().Where(c => c.Tier > -1).OrderBy(c => c.Id).ToListAsync(Ct);
        _ = await db.QxCustomers.Include(c => c.Orders).ThenInclude(o => o.Lines).AsSingleQuery().Where(c => c.Tier > -2).ToListAsync(Ct);

        Assert.Equal(0, Warnings(logs));
        Assert.Equal(QxSeed.Customers.Select(c => (c.Orders.Count, c.Notes.Count)), customers.Select(c => (c.Orders.Count, c.Notes.Count)));
    }

    [Fact]
    public async Task The_warning_is_logged_once_per_plan_and_logger_factory()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using (var db = fixture.Shop(loggerFactory))
        {
            for (var i = 0; i < 3; i++)
            {
                _ = await db.QxCustomers.Include(c => c.Orders).Include(c => c.Notes).Where(c => c.Tier > -3).ToListAsync(Ct);
                _ = db.QxCustomers.Include(c => c.Orders).Include(c => c.Notes).Where(c => c.Tier > -3).ToList();
            }
        }

        // Another context with the same logger factory shares the plan: no new warning.
        await using (var db = fixture.Shop(loggerFactory))
        {
            _ = await db.QxCustomers.Include(c => c.Orders).Include(c => c.Notes).Where(c => c.Tier > -3).ToListAsync(Ct);
        }

        Assert.Equal(1, Warnings(logs));
        Assert.Contains("AsSplitQuery()", logs.Messages.First(m => m.EventId.Id == MicroEventId.MultipleCollectionIncludeWarning.Id).Message, StringComparison.Ordinal);

        // A different query shape is a different plan, and a different logger factory sees the warning too.
        await using (var db = fixture.Shop(loggerFactory))
        {
            _ = await db.QxCustomers.Include(c => c.Orders).ThenInclude(o => o.Lines).Where(c => c.Tier > -3).ToListAsync(Ct);
        }

        Assert.Equal(2, Warnings(logs));

        var otherLogs = new CapturingLoggerProvider();
        using var otherFactory = LoggerFactory.Create(b => b.AddProvider(otherLogs));
        await using (var db = fixture.Shop(otherFactory))
        {
            _ = await db.QxCustomers.Include(c => c.Orders).Include(c => c.Notes).Where(c => c.Tier > -3).ToListAsync(Ct);
        }

        Assert.Equal(1, Warnings(otherLogs));
    }

    [Fact]
    public async Task AsSplitQuery_and_one_collection_do_not_warn()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.Shop(loggerFactory);

        _ = await db.QxCustomers.Include(c => c.Orders).Include(c => c.Notes).AsSplitQuery().Where(c => c.Tier > -4).ToListAsync(Ct);
        _ = await db.QxCustomers.Include(c => c.Orders).Where(c => c.Tier > -4).ToListAsync(Ct);

        Assert.Equal(0, Warnings(logs));
    }
}

[Collection(PostgreSqlQexecCollection.Name)]
public sealed class PostgreSqlMultipleCollectionWarningTests(PostgreSqlQexecFixture fixture) : MultipleCollectionWarningTests(fixture);

[Collection(SqlServerQexecCollection.Name)]
public sealed class SqlServerMultipleCollectionWarningTests(SqlServerQexecFixture fixture) : MultipleCollectionWarningTests(fixture);
