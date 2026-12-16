using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;
using Rarugitu.EfMicro.Providers;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

/// <summary>DIA: diagnostics. PRV: providers (runtime-observable parts).</summary>
public abstract class DiaSpecTests(SpecFixture fixture) : SpecTestBase(fixture)
{
    // Listeners match the test source by name: comparing against the static field inside ShouldListenTo can run
    // while the field is still being initialized (creating the source calls back into the listeners).
    private const string TestSourceName = "Spec.DiaSpecTests";

    private static readonly ActivitySource TestSource = new(TestSourceName);

    private const string Secret = "s3cr3t-value-7781";

    private ShopDb LoggedShop(ILoggerFactory factory, bool sensitive = false)
        => new(Fixture.Options<ShopDb>(b =>
        {
            b.UseLoggerFactory(factory);
            if (sensitive)
            {
                b.EnableSensitiveDataLogging();
            }
        }));

    // ------------------------------------------------------------------ DIA-1

    [Fact]
    [Trait("Requirement", "DIA-1")]
    public async Task Executed_sql_is_logged_with_duration()
    {
        var (factory, logs) = CaptureLogs();
        await using var db = LoggedShop(factory);

        Assert.Equal(2, await db.Orders.Where(o => o.CustomerId == 3).CountAsync(Ct));

        var entry = Assert.Single(logs.Messages, m => m.Message.Contains("Orders", StringComparison.Ordinal) && m.Message.Contains("SELECT", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("ms", entry.Message, StringComparison.Ordinal);
        Assert.True(entry.Level >= LogLevel.Debug);
    }

    [Fact]
    [Trait("Requirement", "DIA-1")]
    public async Task Writes_are_logged_too()
    {
        var (factory, logs) = CaptureLogs();
        await using var db = new WriteDb(Fixture.Options<WriteDb>(b => b.UseLoggerFactory(factory)));

        await db.PlainRows.InsertAsync(new PlainRow { Name = Unique("log"), Counter = 1 }, Ct);
        await db.PlainRows.Where(r => r.Id == -1).ExecuteDeleteAsync(Ct);

        Assert.Contains(logs.Messages, m => m.Message.Contains("INSERT", StringComparison.OrdinalIgnoreCase) && m.Message.Contains("PlainRows", StringComparison.Ordinal));
        Assert.Contains(logs.Messages, m => m.Message.Contains("DELETE", StringComparison.OrdinalIgnoreCase) && m.Message.Contains("PlainRows", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "DIA-1")]
    public async Task Parameter_values_are_hidden_by_default()
    {
        var (factory, logs) = CaptureLogs();
        await using var db = LoggedShop(factory);
        var secret = Secret;

        Assert.Equal(0, await db.Customers.CountAsync(c => c.Name == secret, Ct));

        Assert.NotEmpty(LoggedStatements(logs));
        Assert.DoesNotContain(logs.Messages, m => m.Message.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "DIA-1")]
    public async Task Parameter_values_are_hidden_on_writes_by_default()
    {
        var (factory, logs) = CaptureLogs();
        await using var db = new WriteDb(Fixture.Options<WriteDb>(b => b.UseLoggerFactory(factory)));

        await db.PlainRows.InsertAsync(new PlainRow { Name = Secret + Unique("w"), Counter = 1 }, Ct);

        Assert.Contains(logs.Messages, m => m.Message.Contains("INSERT", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(logs.Messages, m => m.Message.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "DIA-1")]
    public async Task EnableSensitiveDataLogging_logs_parameter_values()
    {
        var (factory, logs) = CaptureLogs();
        await using var db = LoggedShop(factory, sensitive: true);
        var secret = Secret;

        Assert.Equal(0, await db.Customers.CountAsync(c => c.Name == secret, Ct));

        Assert.Contains(logs.Messages, m => m.Message.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "DIA-1")]
    [Trait("Requirement", "CTX-2")]
    public async Task The_logger_factory_from_dependency_injection_is_used()
    {
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddMicroContext<ShopDb>(o => Fixture.UseProvider(o));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        Assert.Equal(3, await scope.ServiceProvider.GetRequiredService<ShopDb>().Carriers.CountAsync(Ct));

        Assert.Contains(logs.Messages, m => m.Message.Contains("Carriers", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "DIA-1")]
    public async Task Failed_commands_are_logged_as_errors_with_the_sql()
    {
        var (factory, logs) = CaptureLogs();
        await using var db = new WriteDb(Fixture.Options<WriteDb>(b => b.UseLoggerFactory(factory)));
        var batch = Unique("dup");
        await db.BulkRows.InsertAsync(new BulkRow { Batch = batch, Seq = 1 }, Ct);

        await ThrowsSpecAsync(() => db.BulkRows.InsertAsync(new BulkRow { Batch = batch, Seq = 1 }, Ct));

        Assert.Contains(logs.Messages, m => m.Level >= LogLevel.Warning && m.Message.Contains("BulkRows", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ DIA-2

    [Fact]
    [Trait("Requirement", "DIA-2")]
    public async Task Commands_emit_activities_with_database_semantic_convention_tags()
    {
        // Activity listeners are process-global: spans from tests running in parallel are captured too,
        // so only spans that are children of this test's own parent activity are considered.
        var activities = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == TestSourceName || s.Name.Contains("EfMicro", StringComparison.OrdinalIgnoreCase),
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => { lock (activities) { activities.Add(a); } },
        };
        ActivitySource.AddActivityListener(listener);
        await using var db = Fixture.Shop();

        using (var parent = TestSource.StartActivity(nameof(Commands_emit_activities_with_database_semantic_convention_tags)))
        {
            Assert.NotNull(parent);
            Assert.Equal(7, await db.Orders.CountAsync(Ct));

            Activity[] mine;
            lock (activities)
            {
                mine = [.. activities.Where(a => a.TraceId == parent.TraceId && a.ParentSpanId == parent.SpanId)];
            }

            var activity = Assert.Single(mine);
            Assert.Contains("Orders", activity.GetTagItem("db.query.text") as string ?? activity.GetTagItem("db.statement") as string ?? string.Empty, StringComparison.Ordinal);
            Assert.Equal(ActivityKind.Client, activity.Kind);
            Assert.NotNull(activity.GetTagItem("db.system.name") ?? activity.GetTagItem("db.system"));
        }
    }

    [Fact]
    [Trait("Requirement", "DIA-2")]
    public async Task Commands_record_duration_metrics()
    {
        // Meter listeners are process-global as well. Measurements are recorded synchronously in the flow of the
        // command, so the ambient activity identifies the ones caused by this test.
        var measurements = new List<string>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == TestSourceName,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(activityListener);
        using var parent = TestSource.StartActivity(nameof(Commands_record_duration_metrics));
        Assert.NotNull(parent);
        var traceId = parent.TraceId;

        void Capture(Instrument instrument)
        {
            if (Activity.Current?.TraceId == traceId)
            {
                lock (measurements)
                {
                    measurements.Add(instrument.Name);
                }
            }
        }

        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name.Contains("EfMicro", StringComparison.OrdinalIgnoreCase))
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<double>((i, _, _, _) => Capture(i));
        listener.SetMeasurementEventCallback<long>((i, _, _, _) => Capture(i));
        listener.SetMeasurementEventCallback<int>((i, _, _, _) => Capture(i));
        listener.Start();
        await using var db = Fixture.Shop();

        Assert.Equal(5, await db.Customers.CountAsync(Ct));

        lock (measurements)
        {
            Assert.Single(measurements, n => n.Contains("duration", StringComparison.OrdinalIgnoreCase));
        }
    }

    // ------------------------------------------------------------------ PRV

    [Fact]
    [Trait("Requirement", "PRV-1")]
    [Trait("Requirement", "PRV-2")]
    public async Task The_configured_provider_runs_end_to_end()
    {
        await using var db = Fixture.Shop();

        var provider = Fixture.Options<ShopDb>().Provider;
        var names = await db.Customers.Where(c => c.Rating >= 3).OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(Ct);

        Assert.Equal(Fixture.IsSqlServer ? "SqlServer" : "PostgreSql", provider?.Name);
        AssertSeq(["Alice", "Carol", "Dave"], names);
    }

    [Fact]
    [Trait("Requirement", "PRV-3")]
    public void The_provider_SPI_is_public_and_experimental()
    {
        var attribute = typeof(DatabaseProvider).GetCustomAttributes(typeof(ExperimentalAttribute), inherit: false).Cast<ExperimentalAttribute>().SingleOrDefault();

        Assert.True(typeof(DatabaseProvider).IsPublic);
        Assert.Equal("EFMICRO001", attribute?.DiagnosticId);
    }
}

[Collection(PostgreSqlSpecCollection.Name)]
public sealed class PostgreSqlDiaSpecTests(PostgreSqlSpecFixture fixture) : DiaSpecTests(fixture);

[Collection(SqlServerSpecCollection.Name)]
public sealed class SqlServerDiaSpecTests(SqlServerSpecFixture fixture) : DiaSpecTests(fixture);
