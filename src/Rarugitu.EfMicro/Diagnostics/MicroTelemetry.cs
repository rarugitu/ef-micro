using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;

namespace Rarugitu.EfMicro.Diagnostics;

/// <summary>
/// Names of EF Micro's OpenTelemetry sources (DIA-2), e.g. <c>tracing.AddSource(MicroDiagnosticNames.ActivitySourceName)</c>
/// and <c>metrics.AddMeter(MicroDiagnosticNames.MeterName)</c>.
/// </summary>
public static class MicroDiagnosticNames
{
    /// <summary>The <see cref="ActivitySource"/> name: one client span per executed command.</summary>
    public const string ActivitySourceName = "Rarugitu.EfMicro";

    /// <summary>The <see cref="Meter"/> name.</summary>
    public const string MeterName = "Rarugitu.EfMicro";

    /// <summary>Histogram of command durations in seconds (OpenTelemetry <c>db.client.operation.duration</c>).</summary>
    public const string OperationDuration = "db.client.operation.duration";

    /// <summary>Histogram of rows returned by queries (OpenTelemetry <c>db.client.response.returned_rows</c>).</summary>
    public const string ReturnedRows = "db.client.response.returned_rows";

    /// <summary>Counter of rows affected by INSERT, UPDATE and DELETE commands.</summary>
    public const string AffectedRows = "rarugitu.efmicro.command.affected_rows";

    /// <summary>Counter of failed commands, tagged with <c>error.type</c>.</summary>
    public const string Errors = "rarugitu.efmicro.command.errors";

    /// <summary>
    /// Up-down counter of the entries in EF Micro's query caches (observed when metrics are collected), tagged with
    /// <c>rarugitu.efmicro.query.cache.kind</c> (<c>query_plan</c>, <c>query_shape</c> or <c>write_plan</c>),
    /// <c>rarugitu.efmicro.context</c> (the context type) and <c>db.system.name</c>. Each cache holds at most 10,000
    /// entries and evicts the least recently used ones beyond that.
    /// </summary>
    public const string QueryCacheEntries = "rarugitu.efmicro.query.cache.entries";

    /// <summary>
    /// Counter of query cache misses, with the tags of <see cref="QueryCacheEntries"/>. A <c>query_plan</c> or
    /// <c>write_plan</c> miss compiles a plan; a <c>query_shape</c> miss runs parameter extraction.
    /// </summary>
    public const string QueryCacheMisses = "rarugitu.efmicro.query.cache.misses";
}

/// <summary>
/// Spans and metrics following the OpenTelemetry database semantic conventions (DIA-2): <c>db.system.name</c>,
/// <c>db.namespace</c>, <c>db.operation.name</c>, <c>db.collection.name</c>, <c>server.address</c>/<c>server.port</c>,
/// <c>error.type</c> and <c>db.query.text</c>. The query text is parameterized, so it never contains values that could
/// carry user data (DIA-1): captured values and constants of strings, binary, date/time, <see cref="Guid"/> and
/// <see langword="decimal"/> are parameters (S-5); only nulls, booleans, numbers and enums written in the query are literals.
/// </summary>
internal static class MicroTelemetry
{
    private static readonly string? Version = typeof(MicroTelemetry).Assembly.GetName().Version?.ToString();

    public static readonly ActivitySource ActivitySource = new(MicroDiagnosticNames.ActivitySourceName, Version);

    private static readonly Meter Meter = new(MicroDiagnosticNames.MeterName, Version);

    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(
        MicroDiagnosticNames.OperationDuration,
        unit: "s",
        description: "Duration of database client operations.",
        tags: null,
        advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.001, 0.005, 0.01, 0.05, 0.1, 0.5, 1, 5, 10] });

    private static readonly Histogram<long> ReturnedRows = Meter.CreateHistogram<long>(
        MicroDiagnosticNames.ReturnedRows,
        unit: "{row}",
        description: "The number of rows returned by the operation.");

    private static readonly Counter<long> AffectedRows = Meter.CreateCounter<long>(
        MicroDiagnosticNames.AffectedRows,
        unit: "{row}",
        description: "The number of rows inserted, updated or deleted.");

    private static readonly Counter<long> Errors = Meter.CreateCounter<long>(
        MicroDiagnosticNames.Errors,
        unit: "{error}",
        description: "The number of failed database operations.");

    // The query caches of every context type (weakly held), observed by the cache size instrument (A-2).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Query.IObservedQueryCache, object?> Caches = new();

    private static readonly ObservableUpDownCounter<long> CacheEntries = Meter.CreateObservableUpDownCounter(
        MicroDiagnosticNames.QueryCacheEntries,
        ObserveCaches,
        unit: "{entry}",
        description: "The number of entries in EF Micro's query caches.");

    private static readonly Counter<long> CacheMisses = Meter.CreateCounter<long>(
        MicroDiagnosticNames.QueryCacheMisses,
        unit: "{miss}",
        description: "The number of query cache misses.");

    /// <summary>Makes <paramref name="cache"/> observable through <see cref="MicroDiagnosticNames.QueryCacheEntries"/>.</summary>
    public static void RegisterCache(Query.IObservedQueryCache cache) => Caches.AddOrUpdate(cache, null);

    /// <summary>Counts a miss of <paramref name="cache"/> (<see cref="MicroDiagnosticNames.QueryCacheMisses"/>).</summary>
    public static void RecordCacheMiss(Query.IObservedQueryCache cache)
    {
        if (CacheMisses.Enabled)
        {
            CacheMisses.Add(1, CacheTags(cache));
        }
    }

    private static IEnumerable<Measurement<long>> ObserveCaches()
    {
        foreach (var (cache, _) in (IEnumerable<KeyValuePair<Query.IObservedQueryCache, object?>>)Caches)
        {
            yield return new Measurement<long>(cache.Count, CacheTags(cache));
        }
    }

    private static TagList CacheTags(Query.IObservedQueryCache cache)
        => new()
        {
            { "rarugitu.efmicro.query.cache.kind", cache.Kind },
            { "rarugitu.efmicro.context", cache.ContextName },
            { "db.system.name", cache.DbSystemName },
        };

    /// <summary>Maps a provider name to the OpenTelemetry <c>db.system.name</c> value.</summary>
    public static string DbSystemName(string? providerName)
        => providerName switch
        {
            "SqlServer" => "microsoft.sql_server",
            "PostgreSql" => "postgresql",
            null => "other_sql",
            _ => providerName.ToLowerInvariant(),
        };

    /// <summary>Starts a client span for <paramref name="command"/>, or returns <see langword="null"/> when nobody listens.</summary>
    public static Activity? StartActivity(string dbSystem, DbCommand command, in CommandInfo info, bool includeQueryText, DateTimeOffset startTime = default)
    {
        if (!ActivitySource.HasListeners())
        {
            return null;
        }

        var activity = ActivitySource.StartActivity(
            info.Table is null ? info.Operation : info.Operation + " " + info.Table,
            ActivityKind.Client,
            Activity.Current?.Context ?? default,
            tags: null,
            links: null,
            startTime: startTime);
        if (activity is null)
        {
            return null;
        }

        if (activity.IsAllDataRequested)
        {
            activity.SetTag("db.system.name", dbSystem);
            activity.SetTag("db.operation.name", info.Operation);
            if (info.Table is not null)
            {
                activity.SetTag("db.collection.name", info.Table);
            }

            if (info.BatchSize > 1)
            {
                activity.SetTag("db.operation.batch.size", info.BatchSize);
            }

            var connection = command.Connection;
            if (connection is not null)
            {
                if (!string.IsNullOrEmpty(connection.Database))
                {
                    activity.SetTag("db.namespace", connection.Database);
                }

                var (address, port) = ParseServer(connection.DataSource);
                if (address is not null)
                {
                    activity.SetTag("server.address", address);
                }

                if (port is not null)
                {
                    activity.SetTag("server.port", port.Value);
                }
            }

            if (includeQueryText)
            {
                activity.SetTag("db.query.text", command.CommandText);
            }
        }

        return activity;
    }

    /// <summary>Records a finished command: stops the span and records metrics. <paramref name="exception"/> is null on success.</summary>
    public static void Record(string dbSystem, DbCommand command, in CommandInfo info, TimeSpan elapsed, int rows, Exception? exception, Activity? activity)
    {
        if (activity is not null)
        {
            if (exception is null)
            {
                if (info.IsQuery && activity.IsAllDataRequested)
                {
                    activity.SetTag("db.response.returned_rows", rows);
                }
            }
            else
            {
                activity.SetTag("error.type", ErrorType(exception));
                // The description is the error type, never the provider message, which can contain data values.
                activity.SetStatus(ActivityStatusCode.Error, ErrorType(exception));
            }

            activity.Stop();
        }

        if (!Duration.Enabled && !ReturnedRows.Enabled && !AffectedRows.Enabled && !Errors.Enabled)
        {
            return;
        }

        var tags = new TagList
        {
            { "db.system.name", dbSystem },
            { "db.operation.name", info.Operation },
        };
        if (info.Table is not null)
        {
            tags.Add("db.collection.name", info.Table);
        }

        var (address, port) = ParseServer(command.Connection?.DataSource);
        if (address is not null)
        {
            tags.Add("server.address", address);
        }

        if (port is not null)
        {
            tags.Add("server.port", port.Value);
        }

        if (exception is not null)
        {
            var errorTags = tags;
            errorTags.Add("error.type", ErrorType(exception));
            Duration.Record(elapsed.TotalSeconds, errorTags);
            Errors.Add(1, errorTags);
            return;
        }

        Duration.Record(elapsed.TotalSeconds, tags);
        if (info.IsQuery)
        {
            ReturnedRows.Record(rows, tags);
        }
        else
        {
            AffectedRows.Add(rows, tags);
        }
    }

    /// <summary>The <c>error.type</c> value: the provider's SQL state or error number when available, else the exception type.</summary>
    private static string ErrorType(Exception exception)
        => exception switch
        {
            DbException { SqlState: { Length: > 0 } sqlState } => sqlState,
            _ => exception.GetType().FullName ?? exception.GetType().Name,
        };

    /// <summary>
    /// Best-effort parsing of <see cref="DbConnection.DataSource"/>: <c>tcp://host:5432</c> (Npgsql),
    /// <c>tcp:host,1433</c> or <c>host\instance</c> (SqlClient).
    /// </summary>
    internal static (string? Address, int? Port) ParseServer(string? dataSource)
    {
        if (string.IsNullOrWhiteSpace(dataSource))
        {
            return (null, null);
        }

        var value = dataSource.Trim();
        foreach (var prefix in (ReadOnlySpan<string>)["tcp://", "tcp:", "np:", "lpc:", "admin:"])
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[prefix.Length..];
                break;
            }
        }

        var comma = value.LastIndexOf(',');
        if (comma > 0 && int.TryParse(value.AsSpan(comma + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var sqlPort))
        {
            return (StripInstance(value[..comma]), sqlPort);
        }

        var colon = value.LastIndexOf(':');
        if (colon > 0 && value.IndexOf(':') == colon && int.TryParse(value.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            return (value[..colon], port);
        }

        return (StripInstance(value), null);

        static string StripInstance(string host)
        {
            var backslash = host.IndexOf('\\');
            return backslash > 0 ? host[..backslash] : host;
        }
    }
}

/// <summary>What a command does, for logs, spans, metrics and interceptors.</summary>
internal readonly record struct CommandInfo(string Operation, string? Table, int BatchSize = 1)
{
    public bool IsQuery => Operation is "SELECT";

    /// <summary>Infers the operation from SQL text, for callers that do not describe their commands.</summary>
    public static CommandInfo Infer(string commandText)
    {
        var span = commandText.AsSpan();
        while (true)
        {
            span = span.TrimStart();
            if (span.StartsWith("--", StringComparison.Ordinal))
            {
                var newline = span.IndexOf('\n');
                span = newline < 0 ? [] : span[(newline + 1)..];
                continue;
            }

            break;
        }

        var end = 0;
        while (end < span.Length && char.IsAsciiLetter(span[end]))
        {
            end++;
        }

        var keyword = span[..end].ToString().ToUpperInvariant();
        return new CommandInfo(keyword switch
        {
            "" => "EXECUTE",
            "WITH" => "SELECT",
            _ => keyword,
        }, null);
    }
}
