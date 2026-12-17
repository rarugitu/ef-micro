using System.Data.Common;
using System.Diagnostics;

namespace Rarugitu.EfMicro.Diagnostics;

/// <summary>
/// Wraps the execution of one command with everything diagnostics needs (DIA-1, DIA-2, DIA-4): interceptors before and
/// after, a client span that is current while the command runs (so ADO.NET provider spans nest under it), metrics and
/// the SQL log. Usage: <c>var scope = await CommandScope.StartAsync(...); scope.Begin();</c>, execute, then
/// <see cref="CompleteAsync"/> or <see cref="FailAsync"/>.
/// </summary>
/// <remarks>
/// <see cref="Begin"/> and the synchronous part of <see cref="CompleteAsync"/>/<see cref="FailAsync"/> must run in the
/// caller's execution context (not inside an <c>async</c> helper), because <see cref="Activity.Current"/> is an
/// AsyncLocal: a span started inside an async method would stop being current when that method returns.
/// </remarks>
internal sealed class CommandScope
{
    private readonly MicroContext _context;
    private readonly DbCommand _command;
    private readonly CommandInfo _info;
    private readonly MicroCommandEventData? _eventData;
    private Activity? _activity;
    private long _start;

    private CommandScope(MicroContext context, DbCommand command, CommandInfo info)
    {
        _context = context;
        _command = command;
        _info = info;
        if (context.Options.Interceptors.Count > 0)
        {
            _eventData = new MicroCommandEventData(context, info.Operation, info.Table, info.BatchSize);
        }
    }

    private MicroLogger Logger => _context.Options.Logger;

    /// <summary>Runs the interceptors' executing hooks. Call <see cref="Begin"/> right before executing the command.</summary>
    public static ValueTask<CommandScope> StartAsync(MicroContext context, DbCommand command, CommandInfo info, CancellationToken cancellationToken)
    {
        var scope = new CommandScope(context, command, info);
        return scope._eventData is null ? ValueTask.FromResult(scope) : InterceptAsync(scope, cancellationToken);

        static async ValueTask<CommandScope> InterceptAsync(CommandScope scope, CancellationToken cancellationToken)
        {
            foreach (var interceptor in scope._context.Options.Interceptors)
            {
                await interceptor.CommandExecutingAsync(scope._command, scope._eventData!, cancellationToken).ConfigureAwait(false);
            }

            return scope;
        }
    }

    /// <summary>The synchronous counterpart of <see cref="StartAsync"/>; also calls <see cref="Begin"/>.</summary>
    public static CommandScope Start(MicroContext context, DbCommand command, CommandInfo info)
    {
        var scope = new CommandScope(context, command, info);
        if (scope._eventData is { } eventData)
        {
            foreach (var interceptor in context.Options.Interceptors)
            {
                interceptor.CommandExecuting(command, eventData);
            }
        }

        scope.Begin();
        return scope;
    }

    /// <summary>Records success: log, span, metrics, then the interceptors' executed hooks.</summary>
    public ValueTask CompleteAsync(int rows, CancellationToken cancellationToken)
    {
        var elapsed = Finish(rows, null);
        return _eventData is { } eventData ? InterceptAsync(this, eventData.Executed(elapsed, rows), cancellationToken) : default;

        static async ValueTask InterceptAsync(CommandScope scope, MicroCommandEventData executed, CancellationToken cancellationToken)
        {
            foreach (var interceptor in scope._context.Options.Interceptors)
            {
                await interceptor.CommandExecutedAsync(scope._command, executed, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The synchronous counterpart of <see cref="CompleteAsync"/>.</summary>
    public void Complete(int rows)
    {
        var elapsed = Finish(rows, null);
        if (_eventData is { } eventData)
        {
            var executed = eventData.Executed(elapsed, rows);
            foreach (var interceptor in _context.Options.Interceptors)
            {
                interceptor.CommandExecuted(_command, executed);
            }
        }
    }

    /// <summary>Records failure: error log, span status, error metrics, then the interceptors' failed hooks.</summary>
    public ValueTask FailAsync(Exception exception)
    {
        var elapsed = Finish(0, exception);
        return _eventData is { } eventData ? InterceptAsync(this, eventData.Failed(elapsed, exception)) : default;

        static async ValueTask InterceptAsync(CommandScope scope, MicroCommandEventData failed)
        {
            foreach (var interceptor in scope._context.Options.Interceptors)
            {
                await interceptor.CommandFailedAsync(scope._command, failed, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The synchronous counterpart of <see cref="FailAsync"/>.</summary>
    public void Fail(Exception exception)
    {
        var elapsed = Finish(0, exception);
        if (_eventData is { } eventData)
        {
            var failed = eventData.Failed(elapsed, exception);
            foreach (var interceptor in _context.Options.Interceptors)
            {
                interceptor.CommandFailed(_command, failed);
            }
        }
    }

    /// <summary>Starts the span (current until completion) and the clock. Call right before executing.</summary>
    public void Begin()
    {
        var logger = Logger;
        _activity = MicroTelemetry.StartActivity(logger.DbSystemName, _command, _info, includeQueryText: true);
        _start = Stopwatch.GetTimestamp();
    }

    private TimeSpan Finish(int rows, Exception? exception)
    {
        var elapsed = Stopwatch.GetElapsedTime(_start);
        var logger = Logger;
        if (exception is null)
        {
            logger.LogCommandExecuted(_command, _start, rows);
        }
        else
        {
            logger.LogCommandError(_command, _start, exception);
        }

        var activity = _activity;
        _activity = null;
        MicroTelemetry.Record(logger.DbSystemName, _command, _info, elapsed, rows, exception, activity, exception is null ? null : logger.ErrorCode(exception));
        return elapsed;
    }
}
