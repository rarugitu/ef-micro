using System.Data.Common;
using System.Diagnostics;

namespace Rarugitu.EfMicro.Diagnostics;

/// <summary>
/// Runs the <see cref="IMicroCommandInterceptor"/> hooks (DIA-4) for a query command. A query's reader stays open while
/// the caller enumerates, so its log line, span and metrics are recorded when the reader is closed
/// (<see cref="MicroLogger.CommandExecuted"/>) rather than through a <see cref="CommandScope"/>; the executed hook runs at
/// the same point, with the number of rows read. Created only when interceptors are registered, so queries without
/// interceptors allocate nothing.
/// </summary>
internal sealed class QueryCommandInterception
{
    private readonly MicroContext _context;
    private readonly DbCommand _command;
    private readonly MicroCommandEventData _eventData;
    private long _start;

    private QueryCommandInterception(MicroContext context, DbCommand command)
    {
        _context = context;
        _command = command;
        _eventData = new MicroCommandEventData(context, "SELECT", null, 1);
    }

    /// <summary>Runs the synchronous executing hooks; call right before executing the command.</summary>
    public static QueryCommandInterception? Executing(MicroContext context, DbCommand command)
    {
        if (context.Options.Interceptors.Count == 0)
        {
            return null;
        }

        var interception = new QueryCommandInterception(context, command);
        foreach (var interceptor in context.Options.Interceptors)
        {
            interceptor.CommandExecuting(command, interception._eventData);
        }

        interception._start = Stopwatch.GetTimestamp();
        return interception;
    }

    /// <summary>Runs the executing hooks; call right before executing the command.</summary>
    public static ValueTask<QueryCommandInterception?> ExecutingAsync(MicroContext context, DbCommand command, CancellationToken cancellationToken)
    {
        return context.Options.Interceptors.Count == 0 ? default : InterceptAsync(context, command, cancellationToken);

        static async ValueTask<QueryCommandInterception?> InterceptAsync(MicroContext context, DbCommand command, CancellationToken cancellationToken)
        {
            var interception = new QueryCommandInterception(context, command);
            foreach (var interceptor in context.Options.Interceptors)
            {
                await interceptor.CommandExecutingAsync(command, interception._eventData, cancellationToken).ConfigureAwait(false);
            }

            interception._start = Stopwatch.GetTimestamp();
            return interception;
        }
    }

    /// <summary>Runs the synchronous executed hooks when the reader is closed.</summary>
    public void Executed(int rows)
    {
        var executed = _eventData.Executed(Stopwatch.GetElapsedTime(_start), rows);
        foreach (var interceptor in _context.Options.Interceptors)
        {
            interceptor.CommandExecuted(_command, executed);
        }
    }

    /// <summary>Runs the executed hooks when the reader is closed.</summary>
    public async ValueTask ExecutedAsync(int rows, CancellationToken cancellationToken)
    {
        var executed = _eventData.Executed(Stopwatch.GetElapsedTime(_start), rows);
        foreach (var interceptor in _context.Options.Interceptors)
        {
            await interceptor.CommandExecutedAsync(_command, executed, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Runs the synchronous failed hooks when executing the command failed.</summary>
    public void Failed(Exception exception)
    {
        var failed = _eventData.Failed(Stopwatch.GetElapsedTime(_start), exception);
        foreach (var interceptor in _context.Options.Interceptors)
        {
            interceptor.CommandFailed(_command, failed);
        }
    }

    /// <summary>Runs the failed hooks when executing the command failed.</summary>
    public async ValueTask FailedAsync(Exception exception)
    {
        var failed = _eventData.Failed(Stopwatch.GetElapsedTime(_start), exception);
        foreach (var interceptor in _context.Options.Interceptors)
        {
            await interceptor.CommandFailedAsync(_command, failed, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
