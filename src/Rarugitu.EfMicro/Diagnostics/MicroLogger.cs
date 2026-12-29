using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Rarugitu.EfMicro.Diagnostics;

/// <summary>Logger categories used by EF Micro.</summary>
public static class MicroLoggerCategories
{
    public const string Command = "Rarugitu.EfMicro.Database.Command";
    public const string Transaction = "Rarugitu.EfMicro.Database.Transaction";
    public const string Query = "Rarugitu.EfMicro.Query";
    public const string Model = "Rarugitu.EfMicro.Model";
}

/// <summary>Event IDs of EF Micro log messages.</summary>
public static class MicroEventId
{
    public static readonly EventId CommandExecuted = new(20101, "Rarugitu.EfMicro.Database.Command.CommandExecuted");
    public static readonly EventId CommandError = new(20102, "Rarugitu.EfMicro.Database.Command.CommandError");
    public static readonly EventId TransactionStarted = new(20200, "Rarugitu.EfMicro.Database.Transaction.TransactionStarted");
    public static readonly EventId TransactionCommitted = new(20202, "Rarugitu.EfMicro.Database.Transaction.TransactionCommitted");
    public static readonly EventId TransactionRolledBack = new(20204, "Rarugitu.EfMicro.Database.Transaction.TransactionRolledBack");

    /// <summary>
    /// A query ran code on the client for the rows it returned, as <c>AllowClientEvaluation()</c> lets it (QRY-8). Logged
    /// once per query shape and logger factory, and again each time the number of rows grew tenfold.
    /// </summary>
    public static readonly EventId ClientEvaluationWarning = new(20500, "Rarugitu.EfMicro.Query.ClientEvaluationWarning");

    public static readonly EventId MultipleCollectionIncludeWarning = new(20504, "Rarugitu.EfMicro.Query.MultipleCollectionIncludeWarning");

    /// <summary>A query cache reached its capacity and evicts entries (A-2). Logged once per cache and logger factory.</summary>
    public static readonly EventId QueryCacheFullWarning = new(20520, "Rarugitu.EfMicro.Query.QueryCacheFullWarning");

    /// <summary>
    /// A query filter uses a value that all contexts share, as <see cref="MicroFilter.Shared{T}"/> lets it (FLT-3). Logged
    /// when the model is built.
    /// </summary>
    public static readonly EventId SharedFilterValueWarning = new(20600, "Rarugitu.EfMicro.Model.SharedFilterValueWarning");
}

/// <summary>
/// Logs executed SQL with duration and row count (DIA-1). Parameter values are shown only with sensitive data logging.
/// Uses <see cref="LoggerMessage"/> templates, so it is NativeAOT-safe and allocation-light when disabled.
/// </summary>
internal sealed partial class MicroLogger
{
    private static readonly Action<ILogger, string, int, string, string, int, string, Exception?> CommandExecutedMessage =
        LoggerMessage.Define<string, int, string, string, int, string>(
            LogLevel.Information,
            MicroEventId.CommandExecuted,
            "Executed DbCommand ({Elapsed}ms, {Rows} rows) [Parameters=[{Parameters}], CommandType='{CommandType}', CommandTimeout='{CommandTimeout}']\n{CommandText}");

    private static readonly Action<ILogger, string, string, string, int, string, Exception?> CommandErrorMessage =
        LoggerMessage.Define<string, string, string, int, string>(
            LogLevel.Error,
            MicroEventId.CommandError,
            "Failed executing DbCommand ({Elapsed}ms) [Parameters=[{Parameters}], CommandType='{CommandType}', CommandTimeout='{CommandTimeout}']\n{CommandText}");

    private static readonly Action<ILogger, string, Exception?> TransactionStartedMessage =
        LoggerMessage.Define<string>(LogLevel.Debug, MicroEventId.TransactionStarted, "Began transaction with isolation level '{IsolationLevel}'.");

    private static readonly Action<ILogger, Exception?> TransactionCommittedMessage =
        LoggerMessage.Define(LogLevel.Debug, MicroEventId.TransactionCommitted, "Committed transaction.");

    private static readonly Action<ILogger, Exception?> TransactionRolledBackMessage =
        LoggerMessage.Define(LogLevel.Debug, MicroEventId.TransactionRolledBack, "Rolled back transaction.");

    private static readonly Action<ILogger, int, string, Exception?> ClientEvaluationWarningMessage =
        LoggerMessage.Define<int, string>(
            LogLevel.Warning,
            MicroEventId.ClientEvaluationWarning,
            "Client evaluation: the database returned {Rows} row(s), and this code ran on the client for them because it has no SQL translation: {ClientCode}. "
            + "Everything the code reads was loaded first. To avoid that, use members that have a translation (QRY-8).");

    private static readonly Action<ILogger, string, Exception?> MultipleCollectionIncludeWarningMessage =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            MicroEventId.MultipleCollectionIncludeWarning,
            "The query loads two or more collection navigations in a single SQL statement, which can multiply the rows returned (cartesian explosion). "
            + "Consider calling AsSplitQuery() to load each collection with its own statement (REL-5). Query: {Query}");

    private static readonly Action<ILogger, string, string, int, Exception?> QueryCacheFullWarningMessage =
        LoggerMessage.Define<string, string, int>(
            LogLevel.Warning,
            MicroEventId.QueryCacheFullWarning,
            "The {Cache} cache of '{Context}' reached its limit of {Capacity} entries: from now on the least recently used entries are evicted "
            + "and compiled again when they are used. This usually means that queries put changing values into the expression tree, for example "
            + "with Expression.Constant(value) in dynamically built queries, instead of capturing them in variables, which become parameters.");

    private static readonly Action<ILogger, string, string, string, Exception?> SharedFilterValueWarningMessage =
        LoggerMessage.Define<string, string, string>(
            LogLevel.Warning,
            MicroEventId.SharedFilterValueWarning,
            "The query filter '{Filter}' on '{EntityType}' uses '{Value}' as the context that built the model captured it, for every context (MicroFilter.Shared). "
            + "This must not be a value of one request, tenant or user (FLT-3).");

    private readonly ILogger _command;
    private readonly ILogger _transaction;
    private readonly ILogger _query;
    private readonly Providers.DatabaseProvider? _provider;

    public MicroLogger(ILoggerFactory? loggerFactory, bool sensitiveDataLogging, Providers.DatabaseProvider? provider = null)
    {
        _command = loggerFactory?.CreateLogger(MicroLoggerCategories.Command) ?? NullLogger.Instance;
        _transaction = loggerFactory?.CreateLogger(MicroLoggerCategories.Transaction) ?? NullLogger.Instance;
        _query = loggerFactory?.CreateLogger(MicroLoggerCategories.Query) ?? NullLogger.Instance;
        SensitiveDataLogging = sensitiveDataLogging;
        _provider = provider;
        DbSystemName = MicroTelemetry.DbSystemName(provider?.Name);
    }

    public bool SensitiveDataLogging { get; }

    /// <summary>QRY-8: client code ran for the <paramref name="rows"/> rows of a query (see <see cref="Query.Execution.ClientEvaluation.ShouldWarn"/>).</summary>
    public void ClientEvaluationWarning(Query.Execution.ClientEvaluation clientEvaluation, int rows)
    {
        if (_query.IsEnabled(LogLevel.Warning) && clientEvaluation.ShouldWarn(_query, rows))
        {
            ClientEvaluationWarningMessage(_query, rows, clientEvaluation.Code, null);
        }
    }

    /// <summary>FLT-3: a query filter shares a captured value between all contexts.</summary>
    public void SharedFilterValueWarning(string filter, string entityType, string value) => SharedFilterValueWarningMessage(_query, filter, entityType, value, null);

    /// <summary>
    /// REL-5: a single query includes two or more collection navigations. Logged once per <paramref name="loggedBy"/>
    /// (the plan's record) and logger factory: the query logger of a factory is the same instance for every context.
    /// </summary>
    public void MultipleCollectionIncludeWarning(Func<string> query, System.Runtime.CompilerServices.ConditionalWeakTable<object, object> loggedBy)
    {
        if (_query.IsEnabled(LogLevel.Warning) && loggedBy.TryAdd(_query, _query))
        {
            MultipleCollectionIncludeWarningMessage(_query, query(), null);
        }
    }

    /// <summary>
    /// A-2: a query cache reached its capacity. Logged once per <paramref name="loggedBy"/> (the cache's record) and logger
    /// factory, like <see cref="MultipleCollectionIncludeWarning"/>.
    /// </summary>
    public void QueryCacheFullWarning(string cache, string context, int capacity, System.Runtime.CompilerServices.ConditionalWeakTable<object, object> loggedBy)
    {
        if (_query.IsEnabled(LogLevel.Warning) && loggedBy.TryAdd(_query, _query))
        {
            QueryCacheFullWarningMessage(_query, cache, context, capacity, null);
        }
    }

    /// <summary>The OpenTelemetry <c>db.system.name</c> of the configured provider (DIA-2).</summary>
    public string DbSystemName { get; }

    /// <summary>
    /// The error code of a failed command for <c>error.type</c> and <c>db.response.status_code</c> (DIA-2): the provider's
    /// (<see cref="Providers.DatabaseProvider.GetErrorCode"/>), or <see langword="null"/> when the exception carries none.
    /// </summary>
    public string? ErrorCode(Exception exception)
        => exception is DbException dbException
            ? _provider is null ? dbException.SqlState is { Length: > 0 } state ? state : null : _provider.GetErrorCode(dbException)
            : null;

    /// <summary>Logs a successful write command (DIA-1).</summary>
    public void LogCommandExecuted(DbCommand command, long startTimestamp, int rows)
    {
        if (_command.IsEnabled(LogLevel.Information))
        {
            CommandExecutedMessage(_command, Elapsed(startTimestamp), rows, FormatParameters(command), command.CommandType.ToString(), command.CommandTimeout, command.CommandText, null);
        }
    }

    /// <summary>
    /// Logs a query whose reader was closed (DIA-1, A-5): <paramref name="elapsed"/> is the execution time (until the reader
    /// opened, like EF Core's "Executed DbCommand"), <paramref name="total"/> the time until the reader was closed, which
    /// includes the time the caller spent between rows.
    /// </summary>
    public void LogQueryExecuted(DbCommand command, TimeSpan elapsed, TimeSpan total, int rows)
    {
        if (_command.IsEnabled(LogLevel.Information))
        {
            QueryExecutedMessage(_command, Milliseconds(elapsed), rows, Milliseconds(total), FormatParameters(command), command.CommandType.ToString(), command.CommandTimeout, command.CommandText);
        }
    }

    [LoggerMessage(
        EventId = 20101,
        EventName = "Rarugitu.EfMicro.Database.Command.CommandExecuted",
        Level = LogLevel.Information,
        Message = "Executed DbCommand ({Elapsed}ms, {Rows} rows read in {TotalElapsed}ms) [Parameters=[{Parameters}], CommandType='{CommandType}', CommandTimeout='{CommandTimeout}']\n{CommandText}")]
    private static partial void QueryExecutedMessage(ILogger logger, string elapsed, int rows, string totalElapsed, string parameters, string commandType, int commandTimeout, string commandText);

    /// <summary>Logs a failed command only (DIA-1).</summary>
    public void LogCommandError(DbCommand command, long startTimestamp, Exception exception)
    {
        if (_command.IsEnabled(LogLevel.Error))
        {
            CommandErrorMessage(_command, Elapsed(startTimestamp), FormatParameters(command), command.CommandType.ToString(), command.CommandTimeout, command.CommandText, exception);
        }
    }

    public void TransactionStarted(System.Data.IsolationLevel isolationLevel) => TransactionStartedMessage(_transaction, isolationLevel.ToString(), null);

    public void TransactionCommitted() => TransactionCommittedMessage(_transaction, null);

    public void TransactionRolledBack() => TransactionRolledBackMessage(_transaction, null);

    private static string Elapsed(long startTimestamp) => Milliseconds(System.Diagnostics.Stopwatch.GetElapsedTime(startTimestamp));

    private static string Milliseconds(TimeSpan elapsed) => elapsed.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture);

    /// <summary>Formats parameters as <c>@p0='value'</c>, or <c>@p0='?'</c> without sensitive data logging.</summary>
    public string FormatParameters(DbCommand command)
    {
        if (command.Parameters.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (var i = 0; i < command.Parameters.Count; i++)
        {
            var parameter = command.Parameters[i];
            if (i > 0)
            {
                builder.Append(", ");
            }

            var name = parameter.ParameterName;
            if (name.Length > 0 && name[0] != '@' && name[0] != ':' && name[0] != '$')
            {
                builder.Append('@');
            }

            builder.Append(name).Append('=');
            if (SensitiveDataLogging)
            {
                builder.Append('\'').Append(FormatValue(parameter.Value)).Append('\'');
            }
            else
            {
                builder.Append("'?'");
            }

            builder.Append(" (DbType = ").Append(parameter.DbType).Append(')');
        }

        return builder.ToString();
    }

    private static string FormatValue(object? value)
        => value switch
        {
            null or DBNull => "NULL",
            byte[] bytes => "0x" + Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 32))) + (bytes.Length > 32 ? "..." : string.Empty),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
}
