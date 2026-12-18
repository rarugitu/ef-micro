using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Writes;

/// <summary>Logging, tracing, metrics and interceptors for writes (DIA-1, DIA-2, DIA-4), run once per provider.</summary>
public abstract class WriteDiagnosticsTests(IDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DbSystem => fixture.Provider == ProviderKind.SqlServer ? "microsoft.sql_server" : "postgresql";

    private static Product NewProduct(string sku) => new() { Sku = sku, Name = "Diag", Price = 1m, IsActive = true };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Requirement", "DIA-1")]
    public async Task Writes_are_logged_with_parameter_values_only_with_sensitive_data_logging(bool sensitive)
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.CreateContext(configure: o => o.UseLoggerFactory(loggerFactory).EnableSensitiveDataLogging(sensitive));
        var sku = TestData.Unique("LOG");
        var product = NewProduct(sku);

        await db.Products.InsertAsync(product, Ct);
        product.Name = "Logged";
        await db.Products.UpdateAsync(product, Ct);
        await db.Products.DeleteAsync(product, Ct);

        var messages = logs.Messages.Where(m => m.Category == MicroLoggerCategories.Command).Select(m => m.Message).ToList();
        Assert.Equal(3, messages.Count);
        Assert.Contains("INSERT INTO", messages[0]);
        Assert.Contains("1 rows", messages[0]);
        Assert.Contains("UPDATE", messages[1]);
        Assert.Contains("DELETE FROM", messages[2]);
        if (sensitive)
        {
            Assert.Contains($"'{sku}'", messages[0]);
            Assert.Contains("'Logged'", messages[1]);
        }
        else
        {
            Assert.All(messages, m => Assert.DoesNotContain(sku, m));
            Assert.All(messages, m => Assert.Contains("'?'", m));
        }
    }

    [Fact]
    [Trait("Requirement", "DIA-1")]
    public async Task Failed_writes_are_logged_as_errors()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.CreateContext(configure: o => o.UseLoggerFactory(loggerFactory));

        await Assert.ThrowsAsync<MicroUpdateException>(() => db.Products.InsertAsync(NewProduct("SKU-001"), Ct));

        var error = Assert.Single(logs.Messages, m => m.Category == MicroLoggerCategories.Command);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Equal(MicroEventId.CommandError, error.EventId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Requirement", "DIA-2")]
    public async Task Commands_create_client_spans_following_OpenTelemetry_conventions(bool sensitive)
    {
        var stopped = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MicroDiagnosticNames.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        await using var db = fixture.CreateContext(configure: o => o.EnableSensitiveDataLogging(sensitive));
        var product = NewProduct(TestData.Unique("SPAN"));

        using (var parent = new Activity("test").Start())
        {
            await db.Products.InsertRangeAsync([product, NewProduct(TestData.Unique("SPAN"))], Ct);
            product.Name = "Traced";
            await db.Products.UpdateAsync(product, Ct);
            await db.Products.CountAsync(p => p.Id == product.Id, Ct);
            await Assert.ThrowsAsync<MicroUpdateException>(() => db.Products.InsertAsync(NewProduct("SKU-001"), Ct));

            var spans = stopped.Where(a => a.ParentSpanId == parent.SpanId).ToList();
            // A query reading a single table names it too (A-5).
            Assert.Equal(["BATCH INSERT Products", "UPDATE Products", "SELECT Products", "INSERT Products"], spans.Select(s => s.DisplayName));
            Assert.All(spans, s => Assert.Equal(ActivityKind.Client, s.Kind));
            Assert.All(spans, s => Assert.Equal(DbSystem, s.GetTagItem("db.system.name")));
            Assert.All(spans, s => Assert.NotNull(s.GetTagItem("server.address")));
            Assert.Equal(2, spans[0].GetTagItem("db.operation.batch.size"));
            Assert.Equal("Products", spans[1].GetTagItem("db.collection.name"));
            Assert.Equal("UPDATE", spans[1].GetTagItem("db.operation.name"));
            Assert.Equal(1, spans[2].GetTagItem("db.response.returned_rows"));
            Assert.Equal(ActivityStatusCode.Error, spans[3].Status);
            Assert.NotNull(spans[3].GetTagItem("error.type"));
            Assert.All(spans, s => Assert.IsType<string>(s.GetTagItem("db.query.text"))); // parameterized text is always recorded
        }
    }

    [Fact]
    [Trait("Requirement", "DIA-2")]
    public async Task Commands_record_duration_rows_and_error_metrics()
    {
        var measurements = new ConcurrentQueue<(string Instrument, double Value, Dictionary<string, object?> Tags)>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == MicroDiagnosticNames.MeterName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => measurements.Enqueue((instrument.Name, value, ToDictionary(tags))));
        meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => measurements.Enqueue((instrument.Name, value, ToDictionary(tags))));
        meterListener.Start();
        await using var db = await WriteSchema.CreateContextAsync(fixture);
        var note = new AuditedNote { Text = TestData.Unique("metric") };

        await db.AuditedNotes.InsertAsync(note, Ct);
        note.Text = "metered";
        await db.AuditedNotes.UpdateAsync(note, Ct);
        await using (var shop = fixture.CreateContext())
        {
            await Assert.ThrowsAsync<MicroUpdateException>(() => shop.Products.InsertAsync(NewProduct("SKU-001"), Ct));
        }

        // The meter is shared by the process: the other provider's tests run at the same time and record to it too.
        var own = measurements.Where(m => Equals(m.Tags.GetValueOrDefault("db.system.name"), DbSystem)).ToList();
        var notes = own.Where(m => Equals(m.Tags.GetValueOrDefault("db.collection.name"), "AuditedNotes")).ToList();
        Assert.Contains(notes, m => m.Instrument == MicroDiagnosticNames.OperationDuration && Equals(m.Tags["db.operation.name"], "INSERT") && m.Value > 0);
        Assert.Contains(notes, m => m.Instrument == MicroDiagnosticNames.AffectedRows && Equals(m.Tags["db.operation.name"], "UPDATE") && m.Value == 1);
        Assert.Contains(own, m => m.Instrument == MicroDiagnosticNames.Errors && Equals(m.Tags.GetValueOrDefault("db.collection.name"), "Products") && m.Tags.ContainsKey("error.type"));

        static Dictionary<string, object?> ToDictionary(ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var result = new Dictionary<string, object?>();
            foreach (var tag in tags)
            {
                result[tag.Key] = tag.Value;
            }

            return result;
        }
    }

    [Fact]
    [Trait("Requirement", "DIA-4")]
    public async Task Interceptors_see_and_can_change_commands()
    {
        var interceptor = new RecordingInterceptor();
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.CreateContext(configure: o => o.AddInterceptors(interceptor).UseLoggerFactory(loggerFactory));
        var product = NewProduct(TestData.Unique("INT"));

        await db.Products.InsertAsync(product, Ct);
        await Assert.ThrowsAsync<MicroUpdateException>(() => db.Products.InsertAsync(NewProduct("SKU-001"), Ct));

        Assert.Equal(["executing INSERT Products", "executed INSERT 1", "executing INSERT Products", "failed INSERT"], interceptor.Events);
        Assert.Same(db, interceptor.Contexts.First());
        Assert.All(logs.Messages.Where(m => m.Category == MicroLoggerCategories.Command), m => Assert.Contains("/* intercepted */", m.Message));
    }

    private sealed class RecordingInterceptor : IMicroCommandInterceptor
    {
        public ConcurrentQueue<string> Events { get; } = new();

        public ConcurrentQueue<MicroContext> Contexts { get; } = new();

        public ValueTask CommandExecutingAsync(DbCommand command, MicroCommandEventData eventData, CancellationToken cancellationToken)
        {
            Contexts.Enqueue(eventData.Context);
            Events.Enqueue($"executing {eventData.Operation} {eventData.TableName}");
            command.CommandText = "/* intercepted */ " + command.CommandText;
            return default;
        }

        public void CommandExecuted(DbCommand command, MicroCommandEventData eventData)
            => Events.Enqueue($"executed {eventData.Operation} {eventData.RowsAffected}");

        public void CommandFailed(DbCommand command, MicroCommandEventData eventData)
        {
            Assert.NotNull(eventData.Exception);
            Events.Enqueue($"failed {eventData.Operation}");
        }
    }
}

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlWriteDiagnosticsTests(PostgreSqlFixture fixture) : WriteDiagnosticsTests(fixture);

[Collection(SqlServerCollection.Name)]
public sealed class SqlServerWriteDiagnosticsTests(SqlServerFixture fixture) : WriteDiagnosticsTests(fixture);
