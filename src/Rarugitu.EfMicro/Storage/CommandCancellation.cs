using System.Data.Common;
using Rarugitu.EfMicro.Providers;

namespace Rarugitu.EfMicro.Storage;

/// <summary>
/// A cancelled command throws <see cref="OperationCanceledException"/>, whatever the driver throws: SqlClient reports
/// most cancellations as a <see cref="DbException"/> ("The request failed to run because the batch is aborted") and some
/// as an <see cref="InvalidOperationException"/> ("Operation cancelled by user."). The driver's exception is the inner one.
/// </summary>
internal static class CommandCancellation
{
    /// <returns>
    /// The exception to throw instead, or <see langword="null"/> when the caller did not cancel, or the command failed for
    /// another reason (<see cref="DatabaseProvider.MayBeCancellation"/>) and the token was only cancelled as well.
    /// </returns>
    public static OperationCanceledException? Explain(Exception exception, string operation, DatabaseProvider provider, CancellationToken cancellationToken)
        => cancellationToken.IsCancellationRequested
           && (exception is DbException databaseError ? provider.MayBeCancellation(databaseError) : exception is InvalidOperationException)
            ? new OperationCanceledException($"EF Micro: {operation} was canceled.", exception, cancellationToken)
            : null;

    /// <summary>Reads the next row of a query. A row that is already buffered costs no state machine.</summary>
    public static Task<bool> ReadRowAsync(DbDataReader reader, DatabaseProvider provider, CancellationToken cancellationToken)
    {
        var read = reader.ReadAsync(cancellationToken);
        return read.IsCompletedSuccessfully ? read : AwaitAsync(read, provider, cancellationToken);

        static async Task<bool> AwaitAsync(Task<bool> read, DatabaseProvider provider, CancellationToken cancellationToken)
        {
            try
            {
                return await read.ConfigureAwait(false);
            }
            catch (Exception e) when (Explain(e, "a query", provider, cancellationToken) is { } canceled)
            {
                throw canceled;
            }
        }
    }

    /// <summary>Closes the reader of a query. Closing reads what is left of the result, so it reports a cancellation as well.</summary>
    public static async ValueTask CloseAsync(DbDataReader reader, DatabaseProvider provider, CancellationToken cancellationToken)
    {
        try
        {
            await reader.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (Explain(e, "a query", provider, cancellationToken) is { } canceled)
        {
            throw canceled;
        }
    }
}
