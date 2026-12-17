using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
#if !SAMPLE_SQLSERVER
using Npgsql;
#endif
using Rarugitu.EfMicro.AotSample.Model;
using Rarugitu.EfMicro.Diagnostics;

namespace Rarugitu.EfMicro.AotSample;

/// <summary>
/// Explicit rollback, savepoints, an external DbConnection + DbTransaction, TransactionScope, InsertRangeAsync inside a
/// transaction, overlapping operations, and concurrent operations outside a transaction (TX-1..TX-6, CTX-4, CTX-5).
/// </summary>
internal sealed class AdvancedTransactionSection : ISampleSection
{
    public string Name => "Savepoints, external DbTransaction, TransactionScope";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        await using (var db = runner.CreateContext())
        {
            await using (var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted))
            {
                runner.Check(ReferenceEquals(db.CurrentTransaction, transaction), "CurrentTransaction");
                await db.Notes.InsertAsync(new Note("tx explicit rollback"));
                await transaction.RollbackAsync();
            }

            runner.Equal(0, await db.Notes.CountAsync(n => n.Text == "tx explicit rollback"), "RollbackAsync");

            await using (var transaction = await db.BeginTransactionAsync())
            {
                await db.Notes.InsertAsync(new Note("sp kept"));
                await transaction.CreateSavepointAsync("before_discard");
                await db.Notes.InsertAsync(new Note("sp discarded"));
                await transaction.RollbackToSavepointAsync("before_discard");
                await transaction.CreateSavepointAsync("second");
                await db.Notes.InsertAsync(new Note("sp after"));
                await transaction.ReleaseSavepointAsync("second");

                // A failing InsertRangeAsync inside the transaction undoes only itself (its own savepoint).
                var duplicate = Guid.CreateVersion7();
                await runner.ThrowsAsync<MicroUpdateException>(() => db.Tags.InsertRangeAsync([new Tag(duplicate, "tx-dup"), new Tag(duplicate, "tx-dup")]), "failing batch inside a transaction");
                await db.Notes.InsertAsync(new Note("sp after failure"));

                // TX-3: an overlapping operation while the transaction is active throws.
                await using (var enumerator = db.Notes.AsAsyncEnumerable().GetAsyncEnumerator())
                {
                    await enumerator.MoveNextAsync();
                    var overlap = await runner.ThrowsAsync<InvalidOperationException>(() => db.Notes.CountAsync(), "overlapping operation in a transaction throws");
                    runner.Check(overlap?.Message.Contains("while a transaction is active", StringComparison.Ordinal) == true, "overlap message");
                }

                await transaction.CommitAsync();
            }

            runner.Sequence(["sp after", "sp after failure", "sp kept"], (await db.Notes.Where(n => n.Text.StartsWith("sp ")).Select(n => n.Text).ToListAsync()).Order(), "savepoint rollback, release and commit");
            runner.Equal(0, await db.Tags.CountAsync(t => t.Label == "tx-dup"), "the failed batch left nothing");

            // CTX-4: outside a transaction one context runs concurrent operations, each on its own connection.
            var a = db.Customers.CountAsync();
            var b = db.Orders.Include(o => o.Lines).ToListAsync();
            var c = db.Notes.Select(n => n.Text).ToListAsync();
            await Task.WhenAll(a, b, c);
            runner.Check(await a == 4 && (await b).Count >= 4 && (await c).Count > 0, "concurrent operations on one context");
        }

        // TX-4 / CTX-5: an external DbConnection and DbTransaction shared with raw ADO.NET.
        await using (var connection = SampleDatabase.CreateConnection(runner.ConnectionString))
        {
            await connection.OpenAsync();
            var options = SampleDatabase.Use(new MicroContextOptionsBuilder<SampleContext>(), connection).Options;
            await using (var db = new SampleContext(options))
            {
                await using (var transaction = await connection.BeginTransactionAsync())
                {
                    db.UseTransaction(transaction);
                    await db.Notes.InsertAsync(new Note("external rolled back"));
                    await using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = "SELECT count(*) FROM aot_sample.notes WHERE text = 'external rolled back'";
                        runner.Equal(1L, Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture), "raw ADO.NET sees the write in the shared transaction");
                    }

                    await transaction.RollbackAsync();
                    db.UseTransaction(null);
                }

                runner.Equal(0, await db.Notes.CountAsync(n => n.Text == "external rolled back"), "rolling back the external transaction discards the write");

                await using (var transaction = await connection.BeginTransactionAsync())
                {
                    db.UseTransaction(transaction);
                    await db.Notes.InsertAsync(new Note("external committed"));
                    await transaction.CommitAsync();
                    db.UseTransaction(null);
                }

                runner.Equal(1, await db.Notes.CountAsync(n => n.Text == "external committed"), "committing the external transaction keeps the write");
            }

            runner.Equal(System.Data.ConnectionState.Open, connection.State, "a supplied connection is never closed or disposed");
        }

        // TX-5: an ambient TransactionScope (completed or not).
        await using (var db = runner.CreateContext())
        {
            using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
            {
                await db.Notes.InsertAsync(new Note("scope discarded"));
            }

            using (var scope = new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
            {
                await db.Notes.InsertAsync(new Note("scope completed"));
                scope.Complete();
            }

            runner.Equal(0, await db.Notes.CountAsync(n => n.Text == "scope discarded"), "an uncompleted TransactionScope rolls back");
            runner.Equal(1, await db.Notes.CountAsync(n => n.Text == "scope completed"), "a completed TransactionScope commits");
        }
    }
}

/// <summary>AddMicroContext / AddMicroContextFactory with a real ServiceProvider (CTX-2, CTX-6).</summary>
internal sealed class DependencyInjectionSection : ISampleSection
{
    public string Name => "DI registration (AddMicroContext, AddMicroContextFactory)";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        services.AddMicroContext<SampleContext>(options => SampleDatabase.Use(options, runner.ConnectionString).UseSnakeCaseNamingConvention());
        services.AddMicroContextFactory<SampleContext>();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        SampleContext first;
        await using (var scope = provider.CreateAsyncScope())
        {
            first = scope.ServiceProvider.GetRequiredService<SampleContext>();
            runner.Check(ReferenceEquals(first, scope.ServiceProvider.GetRequiredService<SampleContext>()), "the context is scoped");
            runner.Equal(4, await first.Customers.CountAsync(), "a DI-created context queries");
            var note = new Note("from DI");
            await first.Notes.InsertAsync(note);
            runner.Check(note.Id > 0, "a DI-created context writes");
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            runner.Check(!ReferenceEquals(first, scope.ServiceProvider.GetRequiredService<SampleContext>()), "each scope gets its own context");
        }

        runner.Check(ReferenceEquals(provider.GetRequiredService<MicroContextOptions<SampleContext>>(), provider.GetRequiredService<MicroContextOptions<SampleContext>>()), "options are a singleton");

        var factory = provider.GetRequiredService<IMicroContextFactory<SampleContext>>();
        await using (var db = factory.CreateContext())
        {
            runner.Equal(1, await db.Notes.CountAsync(n => n.Text == "from DI"), "IMicroContextFactory creates working contexts");
        }

        runner.Check(logs.Entries.Any(e => e.Category == MicroLoggerCategories.Command), "the registered ILoggerFactory receives EF Micro logs");

#if !SAMPLE_SQLSERVER
        // CTX-5: a DbDataSource (NpgsqlDataSource) instead of a connection string. Microsoft.Data.SqlClient has no DbDataSource.
        await using var dataSource = NpgsqlDataSource.Create(runner.ConnectionString);
        await using (var db = new SampleContext(new MicroContextOptionsBuilder<SampleContext>().UseNpgsql(dataSource).Options))
        {
            runner.Equal(4, await db.Customers.CountAsync(), "a context over an NpgsqlDataSource");
        }
#endif
    }
}

/// <summary>ILogger output, sensitive-data logging, ActivitySource spans, Meter instruments, interceptors and the REL-5 warning (DIA-1, DIA-2, DIA-4, REL-5).</summary>
internal sealed class DiagnosticsSection : ISampleSection
{
    public string Name => "Logging, ActivitySource, Meter, interceptors, REL-5 warning";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        var activities = new ConcurrentQueue<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MicroDiagnosticNames.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Enqueue,
        };
        ActivitySource.AddActivityListener(activityListener);

        var measurements = new ConcurrentQueue<(string Instrument, double Value, string? Operation)>();
        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == MicroDiagnosticNames.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => measurements.Enqueue((instrument.Name, value, Operation(tags))));
        meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => measurements.Enqueue((instrument.Name, value, Operation(tags))));
        meterListener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => measurements.Enqueue((instrument.Name, value, Operation(tags))));
        meterListener.Start();

        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        var interceptor = new CountingInterceptor();

        var secretName = "Bob";
        await using (var db = runner.CreateContext(o => o.UseLoggerFactory(loggerFactory).AddInterceptors(interceptor)))
        {
            runner.Equal(1, await db.Customers.CountAsync(c => c.Name == secretName), "logged query runs");
            await db.Notes.InsertAsync(new Note("diagnostics"));
        }

        var commandLogs = logs.Entries.Where(e => e.Category == MicroLoggerCategories.Command && e.EventId.Id == MicroEventId.CommandExecuted.Id).ToList();
        runner.Check(commandLogs.Count >= 2 && commandLogs.Any(e => e.Message.Contains("SELECT", StringComparison.Ordinal)), "executed SQL is logged (DIA-1)");
        runner.Check(commandLogs.All(e => !e.Message.Contains("'Bob'", StringComparison.Ordinal)), "parameter values are not logged by default");

        logs.Clear();
        await using (var db = runner.CreateContext(o => o.UseLoggerFactory(loggerFactory).EnableSensitiveDataLogging()))
        {
            await db.Customers.CountAsync(c => c.Name == secretName);
        }

        runner.Check(logs.Entries.Any(e => e.Category == MicroLoggerCategories.Command && e.Message.Contains("'Bob'", StringComparison.Ordinal)), "EnableSensitiveDataLogging logs parameter values");

        meterListener.RecordObservableInstruments();
        var spans = activities.ToList();
        runner.Check(spans.Any(a => Tag(a, "db.system.name") == SampleDatabase.DbSystemName && Tag(a, "db.operation.name") == "SELECT" && Tag(a, "db.namespace") is not null), "SELECT span with OpenTelemetry tags (DIA-2)");
        runner.Check(spans.Any(a => Tag(a, "db.operation.name") == "INSERT" && Tag(a, "db.collection.name") == "notes"), "INSERT span with the table name");
        runner.Check(spans.All(a => Tag(a, "db.query.text") is not { } text || !text.Contains("'Bob'", StringComparison.Ordinal)), "spans never contain values");
        runner.Check(measurements.Any(m => m.Instrument == MicroDiagnosticNames.OperationDuration && m.Value > 0), "operation duration histogram");
        runner.Check(measurements.Any(m => m.Instrument == MicroDiagnosticNames.ReturnedRows), "returned rows histogram");
        runner.Check(measurements.Any(m => m.Instrument == MicroDiagnosticNames.AffectedRows && m.Operation == "INSERT"), "affected rows histogram");
        runner.Check(interceptor.Executing > 0 && interceptor.Executing == interceptor.Executed, "command interceptor hooks (DIA-4)");

        // REL-5: two collection navigations in one single query log a warning that suggests AsSplitQuery().
        logs.Clear();
        await using (var db = runner.CreateContext(o => o.UseLoggerFactory(loggerFactory)))
        {
#pragma warning disable EFM1004 // deliberate: this query demonstrates the REL-5 runtime warning
            var single = await db.Customers.Include(c => c.Orders).ThenInclude(o => o.Lines).OrderBy(c => c.Name).ToListAsync();
#pragma warning restore EFM1004
            var warnings = logs.Entries.Where(e => e.EventId.Id == MicroEventId.MultipleCollectionIncludeWarning.Id).ToList();
            runner.Check(warnings.Count == 1 && warnings[0].Level == LogLevel.Warning && warnings[0].Message.Contains("AsSplitQuery()", StringComparison.Ordinal), "2+ collection Includes in one query log the REL-5 warning");

            logs.Clear();
            var split = await db.Customers.Include(c => c.Orders).ThenInclude(o => o.Lines).AsSplitQuery().OrderBy(c => c.Name).ToListAsync();
            runner.Check(!logs.Entries.Any(e => e.EventId.Id == MicroEventId.MultipleCollectionIncludeWarning.Id), "AsSplitQuery does not warn");
            runner.Sequence(single.Select(c => c.Orders.Sum(o => o.Lines.Count)), split.Select(c => c.Orders.Sum(o => o.Lines.Count)), "single and split queries agree");
        }

        static string? Operation(ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "db.operation.name")
                {
                    return tag.Value as string;
                }
            }

            return null;
        }

        static string? Tag(Activity activity, string name) => activity.GetTagItem(name) as string;
    }

    private sealed class CountingInterceptor : IMicroCommandInterceptor
    {
        private int _executing;
        private int _executed;

        public int Executing => _executing;

        public int Executed => _executed;

        public void CommandExecuting(System.Data.Common.DbCommand command, MicroCommandEventData eventData) => Interlocked.Increment(ref _executing);

        public void CommandExecuted(System.Data.Common.DbCommand command, MicroCommandEventData eventData) => Interlocked.Increment(ref _executed);
    }
}

/// <summary>A minimal in-memory logger (no console logging package needed).</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => [.. _entries];

    public void Clear() => _entries.Clear();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    internal sealed record LogEntry(string Category, LogLevel Level, EventId EventId, string Message);

    private sealed class Logger(CapturingLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => provider._entries.Enqueue(new LogEntry(category, logLevel, eventId, formatter(state, exception)));
    }
}
