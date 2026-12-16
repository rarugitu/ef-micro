using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Query.Translation;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>Runs a <see cref="QueryPlan"/>: leases a connection, executes, shapes rows and logs (DIA-1).</summary>
internal static class QueryExecutor
{
    public static IEnumerable<T> Enumerate<T>(QueryPlan plan, QueryContext queryContext)
    {
        var context = queryContext.Context;
        using var lease = context.Connections.Lease();
        using var command = plan.CreateCommand(lease, queryContext, context.Options.Provider!.CommandTimeout);
        var logger = context.Options.Logger;
        var start = Stopwatch.GetTimestamp();
        var rows = 0;
        DbDataReader reader;
        try
        {
            reader = command.ExecuteReader();
        }
        catch (Exception e)
        {
            logger.CommandError(command, start, e);
            throw;
        }

        try
        {
            while (reader.Read())
            {
                rows++;
                yield return (T)plan.Shaper.Shape(queryContext, reader)!;
            }
        }
        finally
        {
            reader.Dispose();
            logger.CommandExecuted(command, start, rows);
        }
    }

    public static async IAsyncEnumerable<T> EnumerateAsync<T>(QueryPlan plan, QueryContext queryContext, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var context = queryContext.Context;
        await using var lease = await context.Connections.LeaseAsync(cancellationToken).ConfigureAwait(false);
        await using var command = plan.CreateCommand(lease, queryContext, context.Options.Provider!.CommandTimeout);
        var logger = context.Options.Logger;
        var start = Stopwatch.GetTimestamp();
        var rows = 0;
        DbDataReader reader;
        try
        {
            reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.CommandError(command, start, e);
            throw;
        }

        try
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows++;
                yield return (T)plan.Shaper.Shape(queryContext, reader)!;
            }
        }
        finally
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            logger.CommandExecuted(command, start, rows);
        }
    }

    public static TResult ExecuteSingle<TResult>(QueryPlan plan, QueryContext queryContext)
    {
        using var enumerator = Enumerate<object?>(plan, queryContext).GetEnumerator();
        return Reduce<TResult>(plan, enumerator.MoveNext(), enumerator.MoveNext, enumerator);
    }

    public static async Task<TResult> ExecuteSingleAsync<TResult>(QueryPlan plan, QueryContext queryContext, CancellationToken cancellationToken)
    {
        await using var enumerator = EnumerateAsync<object?>(plan, queryContext, cancellationToken).GetAsyncEnumerator(cancellationToken);
        if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
        {
            return Empty<TResult>(plan);
        }

        var first = enumerator.Current;
        if (plan.Cardinality is ResultCardinality.Single or ResultCardinality.SingleOrDefault && await enumerator.MoveNextAsync().ConfigureAwait(false))
        {
            throw new InvalidOperationException("Sequence contains more than one element.");
        }

        return (TResult)first!;
    }

    private static TResult Reduce<TResult>(QueryPlan plan, bool hasFirst, Func<bool> moveNext, IEnumerator<object?> enumerator)
    {
        if (!hasFirst)
        {
            return Empty<TResult>(plan);
        }

        var first = enumerator.Current;
        if (plan.Cardinality is ResultCardinality.Single or ResultCardinality.SingleOrDefault && moveNext())
        {
            throw new InvalidOperationException("Sequence contains more than one element.");
        }

        return (TResult)first!;
    }

    private static TResult Empty<TResult>(QueryPlan plan)
        => plan.Cardinality is ResultCardinality.FirstOrDefault or ResultCardinality.SingleOrDefault
            ? default!
            : throw new InvalidOperationException("Sequence contains no elements.");
}
