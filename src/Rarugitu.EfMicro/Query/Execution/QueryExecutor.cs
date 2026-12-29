using System.Data.Common;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.Query.Translation;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>
/// Runs a <see cref="QueryPlan"/>: leases a connection, executes, shapes rows and logs (DIA-1). Results stream: the
/// reader stays open while the caller enumerates and the connection is released when enumeration ends or is disposed.
/// </summary>
internal static class QueryExecutor
{
    public static IEnumerable<T> Enumerate<T>(QueryPlan plan, QueryContext queryContext)
    {
        var context = queryContext.Context;
        WarnIfNeeded(plan, queryContext);
        using var lease = context.Connections.Lease();
        var shaper = plan.CreateShaperContext(queryContext);
        if (plan.Mode == ShapingMode.Split)
        {
            var results = RunSplit(plan, queryContext, lease, shaper);
            lease.Complete();
            foreach (var item in results)
            {
                yield return (T)item!;
            }

            yield break;
        }

        var statement = plan.Statements[0];
        using var command = statement.CreateCommand(lease, queryContext, context.Options.Provider!.CommandTimeout);
        var interception = QueryCommandInterception.Executing(context, command);
        var diagnostics = QueryCommandDiagnostics.Begin(context.Options.Logger, command, statement.Info);
        var rows = 0;
        DbDataReader reader;
        try
        {
            reader = command.ExecuteReader();
        }
        catch (Exception e)
        {
            diagnostics.Failed(e);
            interception?.Failed(e);
            if (lease.ExplainCommandError(e, "a query") is { } explained)
            {
                throw explained;
            }

            throw;
        }

        diagnostics.ReaderOpened();

        // Whether the lease ends cleanly (W-2): every row was read, or the caller stopped enumerating while all rows so
        // far were read successfully. Not when executing, reading, shaping or closing the reader threw.
        var finished = false;
        var suspended = false;
        try
        {
            if (plan.Mode == ShapingMode.Simple)
            {
                while (reader.Read())
                {
                    rows++;
                    var item = (T)plan.Complete(shaper, plan.Shaper(shaper, reader))!;
                    suspended = true;
                    yield return item;
                    suspended = false;
                }
            }
            else
            {
                var coordinator = new SingleQueryCoordinator(plan, shaper);
                while (reader.Read())
                {
                    rows++;
                    if (coordinator.ProcessRow(reader, out var completed))
                    {
                        suspended = true;
                        yield return (T)completed!;
                        suspended = false;
                    }
                }

                if (coordinator.TryComplete(out var last))
                {
                    suspended = true;
                    yield return (T)last!;
                    suspended = false;
                }
            }

            finished = true;
        }
        finally
        {
            // Closing the reader reads the rest of the result, which can fail (PostgreSQL). The command is reported anyway.
            try
            {
                diagnostics.Close(reader, rows);
            }
            finally
            {
                WarnClientEvaluation(plan, context, rows);
                interception?.Executed(rows);
            }

            if (finished || suspended)
            {
                lease.Complete();
            }
        }
    }

    public static async IAsyncEnumerable<T> EnumerateAsync<T>(QueryPlan plan, QueryContext queryContext, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var context = queryContext.Context;
        WarnIfNeeded(plan, queryContext);
        await using var lease = await context.Connections.LeaseAsync(cancellationToken).ConfigureAwait(false);
        var shaper = plan.CreateShaperContext(queryContext);
        if (plan.Mode == ShapingMode.Split)
        {
            var results = await RunSplitAsync(plan, queryContext, lease, shaper, cancellationToken).ConfigureAwait(false);
            lease.Complete();
            foreach (var item in results)
            {
                yield return (T)item!;
            }

            yield break;
        }

        var statement = plan.Statements[0];
        await using var command = statement.CreateCommand(lease, queryContext, context.Options.Provider!.CommandTimeout);
        var interception = await QueryCommandInterception.ExecutingAsync(context, command, cancellationToken).ConfigureAwait(false);
        var diagnostics = QueryCommandDiagnostics.Begin(context.Options.Logger, command, statement.Info);
        var rows = 0;
        DbDataReader reader;
        try
        {
            reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            diagnostics.Failed(e);
            if (interception is not null)
            {
                await interception.FailedAsync(e).ConfigureAwait(false);
            }

            if (lease.ExplainCommandError(e, "a query", cancellationToken) is { } explained)
            {
                throw explained;
            }

            throw;
        }

        diagnostics.ReaderOpened();

        // Whether the lease ends cleanly (W-2): every row was read, or the caller stopped enumerating while all rows so
        // far were read successfully. Not when executing, reading, shaping or closing the reader threw.
        var finished = false;
        var suspended = false;
        try
        {
            if (plan.Mode == ShapingMode.Simple)
            {
                while (await CommandCancellation.ReadRowAsync(reader, lease.Provider, cancellationToken).ConfigureAwait(false))
                {
                    rows++;
                    var item = (T)plan.Complete(shaper, plan.Shaper(shaper, reader))!;
                    suspended = true;
                    yield return item;
                    suspended = false;
                }
            }
            else
            {
                var coordinator = new SingleQueryCoordinator(plan, shaper);
                while (await CommandCancellation.ReadRowAsync(reader, lease.Provider, cancellationToken).ConfigureAwait(false))
                {
                    rows++;
                    if (coordinator.ProcessRow(reader, out var completed))
                    {
                        suspended = true;
                        yield return (T)completed!;
                        suspended = false;
                    }
                }

                if (coordinator.TryComplete(out var last))
                {
                    suspended = true;
                    yield return (T)last!;
                    suspended = false;
                }
            }

            finished = true;
        }
        finally
        {
            try
            {
                await CommandCancellation.CloseAsync(reader, lease.Provider, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                diagnostics.Completed(rows);
                WarnClientEvaluation(plan, context, rows);
                if (interception is not null)
                {
                    await interception.ExecutedAsync(rows, cancellationToken).ConfigureAwait(false);
                }
            }

            if (finished || suspended)
            {
                lease.Complete();
            }
        }
    }

    private static void WarnIfNeeded(QueryPlan plan, QueryContext queryContext)
    {
        if (plan.WarnMultipleCollections)
        {
            queryContext.Context.Options.Logger.MultipleCollectionIncludeWarning(plan.WarningQueryText, plan.WarningLoggedBy);
        }
    }

    /// <summary>QRY-8: warns that client code ran for the <paramref name="rows"/> rows that were read.</summary>
    private static void WarnClientEvaluation(QueryPlan plan, MicroContext context, int rows)
    {
        if (plan.ClientEvaluation is { } clientEvaluation)
        {
            context.Options.Logger.ClientEvaluationWarning(clientEvaluation, rows);
        }
    }

    // ------------------------------------------------------------------ split queries (REL-5a)

    private static List<object?> RunSplit(QueryPlan plan, QueryContext queryContext, ConnectionLease lease, ShaperContext shaper)
    {
        var results = new List<object?>();
        var totalRows = 0;
        for (var i = 0; i < plan.Statements.Length; i++)
        {
            var context = queryContext.Context;
            using var command = plan.Statements[i].CreateCommand(lease, queryContext, context.Options.Provider!.CommandTimeout);
            var interception = QueryCommandInterception.Executing(context, command);
            var diagnostics = QueryCommandDiagnostics.Begin(context.Options.Logger, command, plan.Statements[i].Info);
            var rows = 0;
            DbDataReader reader;
            try
            {
                reader = command.ExecuteReader();
            }
            catch (Exception e)
            {
                diagnostics.Failed(e);
                interception?.Failed(e);
                if (lease.ExplainCommandError(e, "a query") is { } explained)
                {
                    throw explained;
                }

                throw;
            }

            diagnostics.ReaderOpened();
            try
            {
                while (reader.Read())
                {
                    rows++;
                    if (i == 0)
                    {
                        results.Add(plan.Shaper(shaper, reader));
                    }
                    else
                    {
                        ShaperRuntime.ProcessCollections(shaper, reader, i);
                    }
                }
            }
            finally
            {
                try
                {
                    diagnostics.Close(reader, rows);
                }
                finally
                {
                    interception?.Executed(rows);
                }
            }

            totalRows += rows;
            if (i == 0 && results.Count == 0)
            {
                break;
            }
        }

        WarnClientEvaluation(plan, queryContext.Context, totalRows);
        plan.CompleteAll(shaper, results);
        return results;
    }

    private static async Task<List<object?>> RunSplitAsync(QueryPlan plan, QueryContext queryContext, ConnectionLease lease, ShaperContext shaper, CancellationToken cancellationToken)
    {
        var results = new List<object?>();
        var totalRows = 0;
        for (var i = 0; i < plan.Statements.Length; i++)
        {
            var context = queryContext.Context;
            await using var command = plan.Statements[i].CreateCommand(lease, queryContext, context.Options.Provider!.CommandTimeout);
            var interception = await QueryCommandInterception.ExecutingAsync(context, command, cancellationToken).ConfigureAwait(false);
            var diagnostics = QueryCommandDiagnostics.Begin(context.Options.Logger, command, plan.Statements[i].Info);
            var rows = 0;
            DbDataReader reader;
            try
            {
                reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                diagnostics.Failed(e);
                if (interception is not null)
                {
                    await interception.FailedAsync(e).ConfigureAwait(false);
                }

                if (lease.ExplainCommandError(e, "a query", cancellationToken) is { } explained)
                {
                    throw explained;
                }

                throw;
            }

            diagnostics.ReaderOpened();
            try
            {
                while (await CommandCancellation.ReadRowAsync(reader, lease.Provider, cancellationToken).ConfigureAwait(false))
                {
                    rows++;
                    if (i == 0)
                    {
                        results.Add(plan.Shaper(shaper, reader));
                    }
                    else
                    {
                        ShaperRuntime.ProcessCollections(shaper, reader, i);
                    }
                }
            }
            finally
            {
                try
                {
                    await CommandCancellation.CloseAsync(reader, lease.Provider, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    diagnostics.Completed(rows);
                    if (interception is not null)
                    {
                        await interception.ExecutedAsync(rows, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            totalRows += rows;
            if (i == 0 && results.Count == 0)
            {
                break;
            }
        }

        WarnClientEvaluation(plan, queryContext.Context, totalRows);
        plan.CompleteAll(shaper, results);
        return results;
    }

    // ------------------------------------------------------------------ ExecuteUpdate/ExecuteDelete (WRT-5)

    public static async Task<int> ExecuteNonQueryAsync(WritePlan plan, QueryContext queryContext, CancellationToken cancellationToken)
    {
        var context = queryContext.Context;
        await using var lease = await context.Connections.LeaseAsync(cancellationToken).ConfigureAwait(false);
        await using var command = plan.CreateCommand(lease, queryContext, context.Options.Provider!.CommandTimeout);

        // Like entity writes: interceptors (DIA-4, A-3), a span that is current while the command runs, metrics and the log.
        var scope = await CommandScope.StartAsync(context, command, new CommandInfo(plan.Operation, plan.TableName), cancellationToken).ConfigureAwait(false);
        scope.Begin();
        int affected;
        try
        {
            affected = plan.SelectsRowCount
                ? Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture)
                : await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await scope.FailAsync(e).ConfigureAwait(false);
            if (lease.ExplainCommandError(e, plan.Operation == "DELETE" ? "ExecuteDelete" : "ExecuteUpdate", cancellationToken) is { } explained)
            {
                throw explained;
            }

            if (WrapWriteError(e, plan, context) is { } wrapped)
            {
                throw wrapped;
            }

            throw;
        }

        lease.Complete();
        await scope.CompleteAsync(affected, cancellationToken).ConfigureAwait(false);
        return affected;
    }

    /// <summary>W-8: provider errors of ExecuteUpdate/ExecuteDelete become <see cref="MicroUpdateException"/>, as for entity writes.</summary>
    private static Exception? WrapWriteError(Exception exception, WritePlan plan, MicroContext context)
    {
        var verb = plan.Operation == "DELETE" ? "ExecuteDelete" : "ExecuteUpdate";
        var what = plan.EntityType is { } entityType
            ? $"{verb} on '{entityType.DisplayName}' ('{plan.TableName}')"
            : $"{verb} on '{plan.TableName}'";
        return Update.WriteErrors.Wrap(exception, what, plan.EntityType?.ClrType, null, context.Options.IsSensitiveDataLoggingEnabled);
    }

    // ------------------------------------------------------------------ single results

    public static TResult ExecuteSingle<TResult>(QueryPlan plan, QueryContext queryContext)
    {
        using var enumerator = Enumerate<object?>(plan, queryContext).GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return Empty<TResult>(plan);
        }

        var first = enumerator.Current;
        if (plan.Cardinality is ResultCardinality.Single or ResultCardinality.SingleOrDefault && enumerator.MoveNext())
        {
            throw new InvalidOperationException("Sequence contains more than one element");
        }

        return Result<TResult>(plan, first);
    }

    public static Task<TResult> ExecuteSingleAsync<TResult>(QueryPlan plan, QueryContext queryContext, CancellationToken cancellationToken)
        => plan.Mode == ShapingMode.Simple
            ? ExecuteSimpleSingleAsync<TResult>(plan, queryContext, cancellationToken)
            : ExecuteSingleFromSequenceAsync<TResult>(plan, queryContext, cancellationToken);

    /// <summary>
    /// <see cref="EnumerateAsync{T}"/> for at most two rows of a plan without collections, in one state machine instead
    /// of an async iterator driven by another one. Same steps in the same order: the second row of Single is shaped
    /// before the error, and the command is logged before the connection is returned.
    /// </summary>
    private static async Task<TResult> ExecuteSimpleSingleAsync<TResult>(QueryPlan plan, QueryContext queryContext, CancellationToken cancellationToken)
    {
        var context = queryContext.Context;
        WarnIfNeeded(plan, queryContext);
        var found = false;
        object? first = null;
        {
            await using var lease = await context.Connections.LeaseAsync(cancellationToken).ConfigureAwait(false);
            var shaper = plan.CreateShaperContext(queryContext);
            await using var command = plan.Statements[0].CreateCommand(lease, queryContext, context.Options.Provider!.CommandTimeout);
            var interception = await QueryCommandInterception.ExecutingAsync(context, command, cancellationToken).ConfigureAwait(false);
            var diagnostics = QueryCommandDiagnostics.Begin(context.Options.Logger, command, plan.Statements[0].Info);
            var rows = 0;
            DbDataReader reader;
            try
            {
                reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                diagnostics.Failed(e);
                if (interception is not null)
                {
                    await interception.FailedAsync(e).ConfigureAwait(false);
                }

                if (lease.ExplainCommandError(e, "a query", cancellationToken) is { } explained)
                {
                    throw explained;
                }

                throw;
            }

            diagnostics.ReaderOpened();
            try
            {
                if (await CommandCancellation.ReadRowAsync(reader, lease.Provider, cancellationToken).ConfigureAwait(false))
                {
                    rows++;
                    first = plan.Complete(shaper, plan.Shaper(shaper, reader));
                    found = true;
                    if (plan.Cardinality is ResultCardinality.Single or ResultCardinality.SingleOrDefault
                        && await CommandCancellation.ReadRowAsync(reader, lease.Provider, cancellationToken).ConfigureAwait(false))
                    {
                        rows++;
                        _ = plan.Shaper(shaper, reader);
                        throw new InvalidOperationException("Sequence contains more than one element");
                    }
                }
            }
            finally
            {
                try
                {
                    await CommandCancellation.CloseAsync(reader, lease.Provider, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    diagnostics.Completed(rows);
                    WarnClientEvaluation(plan, context, rows);
                    if (interception is not null)
                    {
                        await interception.ExecutedAsync(rows, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            lease.Complete();
        }

        return found ? Result<TResult>(plan, first) : Empty<TResult>(plan);
    }

    private static async Task<TResult> ExecuteSingleFromSequenceAsync<TResult>(QueryPlan plan, QueryContext queryContext, CancellationToken cancellationToken)
    {
        await using var enumerator = EnumerateAsync<object?>(plan, queryContext, cancellationToken).GetAsyncEnumerator(cancellationToken);
        if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
        {
            return Empty<TResult>(plan);
        }

        var first = enumerator.Current;
        if (plan.Cardinality is ResultCardinality.Single or ResultCardinality.SingleOrDefault && await enumerator.MoveNextAsync().ConfigureAwait(false))
        {
            throw new InvalidOperationException("Sequence contains more than one element");
        }

        return Result<TResult>(plan, first);
    }

    private static TResult Result<TResult>(QueryPlan plan, object? value)
    {
        if (value is null && plan.Cardinality == ResultCardinality.Scalar && plan.ThrowOnEmptyScalar)
        {
            throw new InvalidOperationException("Sequence contains no elements");
        }

        return (TResult)value!;
    }

    private static TResult Empty<TResult>(QueryPlan plan)
        => plan.Cardinality is ResultCardinality.FirstOrDefault or ResultCardinality.SingleOrDefault or ResultCardinality.Scalar
            ? default!
            : throw new InvalidOperationException("Sequence contains no elements");
}

/// <summary>
/// Groups the rows of a single query with collection joins: rows arrive ordered by the root identifier, so a result is
/// complete when the identifier changes (it is streamed then). Collections are filled from every row; client code that
/// reads them runs when the result is complete (QRY-8).
/// </summary>
internal sealed class SingleQueryCoordinator(QueryPlan plan, ShaperContext shaper)
{
    private object? _currentKey;
    private object? _current;
    private bool _hasCurrent;

    public bool ProcessRow(DbDataReader reader, out object? completed)
    {
        completed = null;
        var done = false;
        var key = KeyReader.ReadIdentifier(reader, plan.RootKeyOrdinals);
        if (!_hasCurrent || !KeyComparer.Instance.Equals(key, _currentKey))
        {
            if (_hasCurrent)
            {
                completed = plan.Complete(shaper, _current);
                done = true;
                shaper.ClearNodeStates();
            }

            _currentKey = key;
            _current = plan.Shaper(shaper, reader);
            _hasCurrent = true;
        }

        ShaperRuntime.ProcessCollections(shaper, reader, 0);
        return done;
    }

    public bool TryComplete(out object? last)
    {
        last = _hasCurrent ? plan.Complete(shaper, _current) : null;
        return _hasCurrent;
    }
}
