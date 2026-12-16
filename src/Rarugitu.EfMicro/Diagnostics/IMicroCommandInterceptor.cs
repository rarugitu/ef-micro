using System.Data.Common;

namespace Rarugitu.EfMicro.Diagnostics;

/// <summary>
/// Observes (and may modify) the ADO.NET commands EF Micro executes (DIA-4). Register instances with
/// <c>MicroContextOptionsBuilder.AddInterceptors</c>. Every member has a no-op default, so implement only what you need.
/// </summary>
/// <remarks>
/// <see cref="CommandExecutingAsync"/> runs after the parameters are set and before execution, so it can change the
/// command text, parameters or timeout. Exceptions thrown by an interceptor propagate to the caller. Interceptors are
/// shared by every context built from the same options and must be thread-safe.
/// </remarks>
public interface IMicroCommandInterceptor
{
    /// <summary>Called before a command is executed on a synchronous path.</summary>
    void CommandExecuting(DbCommand command, MicroCommandEventData eventData)
    {
    }

    /// <summary>Called after a command completed successfully on a synchronous path.</summary>
    void CommandExecuted(DbCommand command, MicroCommandEventData eventData)
    {
    }

    /// <summary>Called when a command failed on a synchronous path.</summary>
    void CommandFailed(DbCommand command, MicroCommandEventData eventData)
    {
    }

    /// <summary>Called before a command is executed. Defaults to <see cref="CommandExecuting"/>.</summary>
    ValueTask CommandExecutingAsync(DbCommand command, MicroCommandEventData eventData, CancellationToken cancellationToken)
    {
        CommandExecuting(command, eventData);
        return default;
    }

    /// <summary>Called after a command completed successfully. Defaults to <see cref="CommandExecuted"/>.</summary>
    ValueTask CommandExecutedAsync(DbCommand command, MicroCommandEventData eventData, CancellationToken cancellationToken)
    {
        CommandExecuted(command, eventData);
        return default;
    }

    /// <summary>Called when a command failed. Defaults to <see cref="CommandFailed"/>.</summary>
    ValueTask CommandFailedAsync(DbCommand command, MicroCommandEventData eventData, CancellationToken cancellationToken)
    {
        CommandFailed(command, eventData);
        return default;
    }
}

/// <summary>Describes a command passed to an <see cref="IMicroCommandInterceptor"/>.</summary>
public sealed class MicroCommandEventData
{
    internal MicroCommandEventData(MicroContext context, string operation, string? tableName, int batchSize)
    {
        Context = context;
        Operation = operation;
        TableName = tableName;
        BatchSize = batchSize;
    }

    /// <summary>The context instance executing the command.</summary>
    public MicroContext Context { get; }

    /// <summary>The operation, e.g. <c>SELECT</c>, <c>INSERT</c>, <c>BATCH INSERT</c>, <c>UPDATE</c>, <c>DELETE</c>.</summary>
    public string Operation { get; }

    /// <summary>The table written to, when the command targets one table.</summary>
    public string? TableName { get; }

    /// <summary>The number of statements in the command (more than 1 for batched inserts).</summary>
    public int BatchSize { get; }

    /// <summary>How long the command took (set for executed and failed events).</summary>
    public TimeSpan Duration { get; private init; }

    /// <summary>The number of rows affected or read (set for executed events).</summary>
    public int RowsAffected { get; private init; }

    /// <summary>The exception (set for failed events).</summary>
    public Exception? Exception { get; private init; }

    internal MicroCommandEventData Executed(TimeSpan duration, int rows)
        => new(Context, Operation, TableName, BatchSize) { Duration = duration, RowsAffected = rows };

    internal MicroCommandEventData Failed(TimeSpan duration, Exception exception)
        => new(Context, Operation, TableName, BatchSize) { Duration = duration, Exception = exception };
}
