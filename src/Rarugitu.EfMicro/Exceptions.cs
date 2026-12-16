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

/// <summary>Thrown when a write (insert, update, delete) fails in the database.</summary>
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

    /// <summary>The primary key values of the entity whose write failed, when known.</summary>
    public IReadOnlyList<object?> KeyValues { get; } = [];
}

/// <summary>
/// Thrown when <c>UpdateAsync</c>/<c>DeleteAsync</c> affects no rows: the row is missing, its concurrency token changed,
/// or a write-applied query filter excluded it (WRT-3, WRT-4, CON-3, FLT-5).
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
