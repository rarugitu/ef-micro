namespace Rarugitu.EfMicro;

/// <summary>Base class for exceptions thrown by EF Micro.</summary>
public class MicroException : Exception
{
    public MicroException()
    {
    }

    public MicroException(string message)
        : base(message)
    {
    }

    public MicroException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when a write fails in the database: an entity write (insert, update, delete) or an
/// <c>ExecuteUpdateAsync</c>/<c>ExecuteDeleteAsync</c>. The provider exception is the <see cref="Exception.InnerException"/>;
/// its message is copied only with sensitive data logging.
/// </summary>
public class MicroUpdateException : MicroException
{
    public MicroUpdateException()
    {
    }

    public MicroUpdateException(string message)
        : base(message)
    {
    }

    public MicroUpdateException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public MicroUpdateException(string message, Type? entityType, IReadOnlyList<object?>? keyValues, Exception? innerException = null)
        : base(message, innerException)
    {
        EntityType = entityType;
        KeyValues = keyValues ?? [];
    }

    /// <summary>The CLR type of the entity whose write failed, when known.</summary>
    public Type? EntityType { get; }

    /// <summary>
    /// The primary key values of the entity whose write failed, when known. They are always set here, but appear in the
    /// message only with sensitive data logging, because keys can be personal data.
    /// </summary>
    public IReadOnlyList<object?> KeyValues { get; } = [];

    /// <summary>
    /// For <c>InsertRangeAsync</c>: the index, in the collection passed to it, of the entity whose INSERT failed, when
    /// known (then <see cref="KeyValues"/> are that entity's). It is known when the batch reads results per statement
    /// (generated values, or SQL Server's row counts) or holds one row; otherwise <see langword="null"/>.
    /// </summary>
    public int? EntityIndex { get; init; }
}

/// <summary>
/// Thrown when <c>UpdateAsync</c>/<c>DeleteAsync</c> affects no rows: the row is missing, its concurrency token changed,
/// or a write-applied query filter excluded it (WRT-3, WRT-4, CON-3, FLT-5). The entity's key values are in
/// <see cref="MicroUpdateException.KeyValues"/>; the message names them only with sensitive data logging.
/// </summary>
public class MicroConcurrencyException : MicroUpdateException
{
    public MicroConcurrencyException()
    {
    }

    public MicroConcurrencyException(string message)
        : base(message)
    {
    }

    public MicroConcurrencyException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public MicroConcurrencyException(string message, Type? entityType, IReadOnlyList<object?>? keyValues, Exception? innerException = null)
        : base(message, entityType, keyValues, innerException)
    {
    }
}
