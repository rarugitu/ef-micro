using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Infra;

/// <summary>
/// A-5: query timing (execution time in the log line and the duration metric, the total time separately), span nesting
/// (the ADO.NET provider's span is a child of EF Micro's for queries and set-based writes), <c>db.collection.name</c> on
/// query spans, and the database error code as <c>error.type</c>.
/// </summary>
public abstract partial class InfraDiagnosticsTests(InfraFixture fixture)
{
    // Listeners match the test source by name (see DiaSpecTests): spans and measurements are process-global, so only
    // those under this test's own parent activity are considered.
    private const string TestSourceName = "Fixes.Infra.InfraDiagnosticsTests";

    private static readonly ActivitySource TestSource = new(TestSourceName);

    private static readonly TimeSpan ConsumerDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>The time the caller spends between rows (3 rows), minus a margin for timer and rounding granularity.</summary>
    private static readonly double ConsumerMilliseconds = (3 * ConsumerDelay.TotalMilliseconds) - 15;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"Executed DbCommand \((\d+)ms, (\d+) rows read in (\d+)ms\)")]
    private static partial Regex ExecutedLine();

    /// <summary>Spans of EF Micro and of the ADO.NET provider (Npgsql), started and stopped, under a parent of this test.</summary>
    private sealed class Spans : IDisposable
    {
        private readonly ActivityListener _listener;
        private readonly IDisposable? _sqlClient;

        public Spans()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = s => s.Name is TestSourceName or MicroDiagnosticNames.ActivitySourceName or "Npgsql",
                Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStarted = a => Started.Enqueue(a),
                ActivityStopped = a => Stopped.Enqueue(a),
            };
            ActivitySource.AddActivityListener(_listener);

            // SqlClient has no spans of its own: OpenTelemetry's instrumentation creates them from these events, as a child
            // of the activity current when the command is written.
            _sqlClient = DiagnosticListener.AllListeners.Subscribe(new Observer<DiagnosticListener>(listener =>
            {
                if (listener.Name == "SqlClientDiagnosticListener")
                {
                    listener.Subscribe(new Observer<KeyValuePair<string, object?>>(e =>
                    {
                        if (e.Key.EndsWith("WriteCommandBefore", StringComparison.Ordinal) && Activity.Current is { } current)
                        {
                            SqlClientParents.Enqueue(current);
                        }
                    }));
                }
            }));
        }

        public ConcurrentQueue<Activity> Started { get; } = new();

        public ConcurrentQueue<Activity> Stopped { get; } = new();

        /// <summary>The activity current when SqlClient wrote each command.</summary>
        public ConcurrentQueue<Activity> SqlClientParents { get; } = new();

        public Activity Parent(string name) => TestSource.StartActivity(name) ?? throw new InvalidOperationException("The test source is not sampled.");

        public List<Activity> MicroSpans(Activity parent, bool started = false)
            => [.. (started ? Started : Stopped).Where(a => a.Source.Name == MicroDiagnosticNames.ActivitySourceName && a.ParentSpanId == parent.SpanId && a.TraceId == parent.TraceId)];

        /// <summary>The parent span of each command the provider executed in the trace of <paramref name="parent"/>.</summary>
        public List<string> ProviderParents(Activity parent, bool sqlServer)
            => sqlServer
                ? [.. SqlClientParents.Where(a => a.TraceId == parent.TraceId).Select(a => a.SpanId.ToHexString()).Order()]
                : [.. Stopped.Where(a => a.Source.Name == "Npgsql" && a.TraceId == parent.TraceId).Select(a => a.ParentSpanId.ToHexString()).Order()];

        public void Dispose()
        {
            _listener.Dispose();
            _sqlClient?.Dispose();
        }
    }

    private sealed class Observer<T>(Action<T> next) : IObserver<T>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(T value) => next(value);
    }

    /// <summary>Measurements of EF Micro's instruments recorded in the trace of an activity of this test.</summary>
    private sealed class Measurements : IDisposable
    {
        private readonly MeterListener _listener;

        public Measurements(ActivityTraceId traceId)
        {
            _listener = new MeterListener
            {
                InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == MicroDiagnosticNames.MeterName)
                    {
                        l.EnableMeasurementEvents(instrument);
                    }
                },
            };
            _listener.SetMeasurementEventCallback<double>((i, v, t, _) => Add(i, v, t));
            _listener.SetMeasurementEventCallback<long>((i, v, t, _) => Add(i, v, t));
            _listener.Start();

            void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
            {
                if (Activity.Current?.TraceId == traceId)
                {
                    All.Enqueue((instrument.Name, value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value)));
                }
            }
        }

        public ConcurrentQueue<(string Instrument, double Value, Dictionary<string, object?> Tags)> All { get; } = new();

        public void Dispose() => _listener.Dispose();
    }

    private (InfraDb Db, CapturingLoggerProvider Logs, ILoggerFactory Factory) LoggedDb()
    {
        var logs = new CapturingLoggerProvider();
        var factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        return (fixture.Db(factory), logs, factory);
    }

    private static (int Elapsed, int Rows, int Total) ExecutedLog(CapturingLoggerProvider logs, string table)
    {
        var line = Assert.Single(logs.Messages, m => m.EventId.Id == 20101 && m.Message.Contains(table, StringComparison.Ordinal)).Message;
        var match = ExecutedLine().Match(line);
        Assert.True(match.Success, line);
        int Group(int i) => int.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture);
        return (Group(1), Group(2), Group(3));
    }

    [Fact]
    public async Task A_streamed_query_logs_its_execution_time_and_its_total_time_separately()
    {
        var (db, logs, factory) = LoggedDb();
        using var _ = factory;
        await using var __ = db;
        using var spans = new Spans();
        using var parent = spans.Parent(nameof(A_streamed_query_logs_its_execution_time_and_its_total_time_separately));
        using var measurements = new Measurements(parent.TraceId);

        var read = 0;
        await foreach (var item in db.InfraItems.Where(i => i.Id <= 3).OrderBy(i => i.Id).AsAsyncEnumerable().WithCancellation(Ct))
        {
            if (read++ == 0)
            {
                // In flight: EF Micro's span started with the command and is still open.
                var running = Assert.Single(spans.MicroSpans(parent, started: true));
                Assert.False(running.IsStopped);
            }

            Assert.Same(parent, Activity.Current);
            await Task.Delay(ConsumerDelay, Ct);
        }

        // The execution time excludes the time spent between rows; the total time includes it.
        var (elapsed, rows, total) = ExecutedLog(logs, "InfraItems");
        Assert.Equal(3, rows);
        Assert.True(total - elapsed >= ConsumerMilliseconds, $"{elapsed}ms executing, {total}ms in total");

        var span = Assert.Single(spans.MicroSpans(parent));
        Assert.True(span.Duration.TotalMilliseconds >= ConsumerMilliseconds, $"The span covers reading the rows ({span.Duration}).");
        Assert.Contains(span.Events, e => e.Name == "received-first-response");
        Assert.Equal("InfraItems", span.GetTagItem("db.collection.name"));
        Assert.Equal("SELECT InfraItems", span.DisplayName);
        Assert.Equal(3, span.GetTagItem("db.response.returned_rows"));

        var duration = Assert.Single(measurements.All, m => m.Instrument == MicroDiagnosticNames.OperationDuration);
        Assert.InRange(duration.Value * 1000, elapsed - 1, elapsed + 1);
        Assert.Equal("InfraItems", duration.Tags["db.collection.name"]);
    }

    [Fact]
    public void A_synchronous_streamed_query_logs_its_execution_time_and_keeps_the_callers_activity()
    {
        var (db, logs, factory) = LoggedDb();
        using var _ = factory;
        using var __ = db;
        using var spans = new Spans();
        using var parent = spans.Parent(nameof(A_synchronous_streamed_query_logs_its_execution_time_and_keeps_the_callers_activity));

        foreach (var item in db.InfraItems.Where(i => i.Id <= 3).OrderBy(i => i.Id))
        {
            Assert.Same(parent, Activity.Current);
            Thread.Sleep(ConsumerDelay);
        }

        Assert.Same(parent, Activity.Current);
        var (elapsed, rows, total) = ExecutedLog(logs, "InfraItems");
        Assert.Equal(3, rows);
        Assert.True(total - elapsed >= ConsumerMilliseconds, $"{elapsed}ms executing, {total}ms in total");
        Assert.True(Assert.Single(spans.MicroSpans(parent)).Duration.TotalMilliseconds >= ConsumerMilliseconds);
    }

    [Fact]
    public async Task The_providers_span_is_a_child_of_the_query_span()
    {
        await using var db = fixture.Db();
        using var spans = new Spans();
        using var parent = spans.Parent(nameof(The_providers_span_is_a_child_of_the_query_span));

        Assert.Equal(10, await db.InfraItems.CountAsync(i => i.GroupId == 1, Ct));
        Assert.Equal(3, (await db.InfraGroups.OrderBy(g => g.Id).ToListAsync(Ct)).Count);
        Assert.Equal(30, db.InfraItems.ToList().Count);

        var micro = spans.MicroSpans(parent);
        Assert.Equal(3, micro.Count);
        Assert.Equal(micro.Select(s => s.SpanId.ToHexString()).Order(), spans.ProviderParents(parent, fixture.IsSqlServer));
        Assert.All(micro, s => Assert.Equal(fixture.DbSystem, s.GetTagItem("db.system.name")));
    }

    [Fact]
    public async Task The_providers_span_is_a_child_of_the_ExecuteUpdate_and_ExecuteDelete_spans()
    {
        await using var db = fixture.Db();
        using var spans = new Spans();
        using var parent = spans.Parent(nameof(The_providers_span_is_a_child_of_the_ExecuteUpdate_and_ExecuteDelete_spans));

        Assert.Equal(0, await db.InfraItems.Where(i => i.Rank > 100).ExecuteUpdateAsync(s => s.SetProperty(i => i.Rank, 0), Ct));
        Assert.Equal(0, await db.InfraItems.Where(i => i.Rank > 100).ExecuteDeleteAsync(Ct));

        var micro = spans.MicroSpans(parent);
        Assert.Equal(["DELETE InfraItems", "UPDATE InfraItems"], micro.Select(s => s.DisplayName).Order());
        Assert.Equal(micro.Select(s => s.SpanId.ToHexString()).Order(), spans.ProviderParents(parent, fixture.IsSqlServer));
    }

    [Fact]
    public async Task Query_spans_name_the_table_only_when_the_query_reads_one_table()
    {
        await using var db = fixture.Db();
        using var spans = new Spans();
        using var parent = spans.Parent(nameof(Query_spans_name_the_table_only_when_the_query_reads_one_table));

        _ = await db.InfraItems.Where(i => i.Rank > 3).Select(i => i.Name).ToListAsync(Ct);
        _ = await db.InfraItems.OrderBy(i => i.Id).Skip(2).Take(3).Distinct().CountAsync(Ct);
        _ = await db.InfraItems.Select(i => new { i.Name, Group = i.Group!.Name }).ToListAsync(Ct);
        _ = await db.InfraGroups.Include(g => g.Items).AsSplitQuery().ToListAsync(Ct);

        var names = spans.MicroSpans(parent).OrderBy(s => s.StartTimeUtc).Select(s => (s.DisplayName, s.GetTagItem("db.collection.name"))).ToList();
        Assert.Equal(
            [
                ("SELECT InfraItems", "InfraItems"),
                ("SELECT InfraItems", "InfraItems"),
                ("SELECT", null),
                ("SELECT InfraGroups", "InfraGroups"),
                ("SELECT", null),
            ],
            names);
    }

    [Fact]
    public async Task Failed_queries_report_the_database_error_code()
    {
        var (db, logs, factory) = LoggedDb();
        using var _ = factory;
        await using var __ = db;
        using var spans = new Spans();
        using var parent = spans.Parent(nameof(Failed_queries_report_the_database_error_code));
        using var measurements = new Measurements(parent.TraceId);
        var code = fixture.IsSqlServer ? "208" : "42P01"; // invalid object name / undefined table

        await Assert.ThrowsAnyAsync<Exception>(() => db.InfraGhosts.ToListAsync(Ct));

        var span = Assert.Single(spans.MicroSpans(parent));
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal(code, span.GetTagItem("error.type"));
        Assert.Equal(code, span.GetTagItem("db.response.status_code"));
        Assert.Equal(code, span.StatusDescription);
        var error = Assert.Single(measurements.All, m => m.Instrument == MicroDiagnosticNames.Errors);
        Assert.Equal(code, error.Tags["error.type"]);
        Assert.Equal(code, error.Tags["db.response.status_code"]);
        Assert.Contains(logs.Messages, m => m.Level == LogLevel.Error && m.Message.Contains("InfraGhosts", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_query_whose_reader_fails_to_close_is_reported_like_any_other(bool async)
    {
        var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        var hook = new ExecutedCounter();
        await using var db = new InfraDb(fixture.UseProvider(new MicroContextOptionsBuilder<InfraDb>()).UseLoggerFactory(factory).AddInterceptors(hook).Options);
        using var spans = new Spans();
        using var parent = spans.Parent(nameof(A_query_whose_reader_fails_to_close_is_reported_like_any_other));
        using var measurements = new Measurements(parent.TraceId);

        // Row 11 divides by zero. The caller stops before it, and PostgreSQL reports it when the reader is closed.
        var query = db.InfraItems.OrderBy(i => i.Id).Select(i => 10 / i.Rank);
        var error = await Record.ExceptionAsync(async () =>
        {
            if (async)
            {
                await foreach (var _ in query.AsAsyncEnumerable().WithCancellation(Ct))
                {
                    break;
                }
            }
            else
            {
                foreach (var _ in query)
                {
                    break;
                }
            }
        });

        if (!fixture.IsSqlServer)
        {
            Assert.Equal("22012", Assert.IsAssignableFrom<System.Data.Common.DbException>(error).SqlState);
        }

        Assert.Equal(1, ExecutedLog(logs, "InfraItems").Rows);
        Assert.Equal(1, hook.Executed);
        Assert.Single(spans.MicroSpans(parent));
        Assert.Single(measurements.All, m => m.Instrument == MicroDiagnosticNames.OperationDuration);
    }

    private sealed class ExecutedCounter : IMicroCommandInterceptor
    {
        public int Executed { get; private set; }

        public void CommandExecuted(System.Data.Common.DbCommand command, MicroCommandEventData eventData) => Executed++;

        public ValueTask CommandExecutedAsync(System.Data.Common.DbCommand command, MicroCommandEventData eventData, CancellationToken cancellationToken)
        {
            Executed++;
            return ValueTask.CompletedTask;
        }
    }
}

[Collection(PostgreSqlInfraCollection.Name)]
public sealed class PostgreSqlInfraDiagnosticsTests(PostgreSqlInfraFixture fixture) : InfraDiagnosticsTests(fixture);

[Collection(SqlServerInfraCollection.Name)]
public sealed class SqlServerInfraDiagnosticsTests(SqlServerInfraFixture fixture) : InfraDiagnosticsTests(fixture);
