using System.Data.Common;

namespace Rarugitu.EfMicro.Update;

/// <summary>
/// Turns provider errors of writes (entity writes and ExecuteUpdate/ExecuteDelete) into <see cref="MicroUpdateException"/>
/// with the provider exception as the inner exception (ARCHITECTURE §7). A provider error caused by cancellation becomes
/// <see cref="OperationCanceledException"/>; any other exception is left alone.
/// </summary>
internal static class WriteErrors
{
    /// <param name="exception">The exception thrown while executing the command.</param>
    /// <param name="what">What failed, e.g. <c>inserting a 'Widget' in 'Widgets'</c>.</param>
    /// <param name="entityType">The CLR type of the entity written, when known.</param>
    /// <param name="keyValues">The key values of the entity written, when known.</param>
    /// <param name="includeProviderMessage">
    /// Whether to copy the provider message: it can contain data (e.g. SQL Server's "The duplicate key value is (...)"),
    /// so only with sensitive data logging.
    /// </param>
    /// <param name="cancellationToken">The operation's token.</param>
    /// <param name="hint">A sentence appended to the message, computed from the provider error (never data).</param>
    /// <param name="entityIndex">The failing entity's index in an <c>InsertRangeAsync</c> range, when known.</param>
    /// <returns>The exception to throw instead, or <see langword="null"/> to rethrow <paramref name="exception"/>.</returns>
    public static Exception? Wrap(
        Exception exception,
        string what,
        Type? entityType,
        IReadOnlyList<object?>? keyValues,
        bool includeProviderMessage,
        CancellationToken cancellationToken,
        Func<DbException, string?>? hint = null,
        int? entityIndex = null)
    {
        if (exception is not DbException dbException)
        {
            return null;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new OperationCanceledException("EF Micro: the write was canceled.", dbException, cancellationToken);
        }

        var message = includeProviderMessage
            ? $"EF Micro: {what} failed: {dbException.Message}"
            : $"EF Micro: {what} failed ({ErrorCode(dbException)}). See the inner exception for details.";
        if (hint?.Invoke(dbException) is { } text)
        {
            message += " " + text;
        }

        return new MicroUpdateException(message, entityType, keyValues, dbException) { EntityIndex = entityIndex };
    }

    public static string ErrorCode(DbException exception)
        => exception.SqlState is { Length: > 0 } sqlState ? "SQLSTATE " + sqlState : exception.GetType().Name;
}
