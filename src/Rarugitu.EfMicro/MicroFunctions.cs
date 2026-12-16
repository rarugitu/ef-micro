namespace Rarugitu.EfMicro;

/// <summary>Database functions usable in LINQ queries; they translate to SQL and cannot run on the client (QRY-4).</summary>
public static class MicroFunctions
{
    /// <summary>SQL <c>LIKE</c>.</summary>
    public static bool Like(string? matchExpression, string? pattern)
        => throw new InvalidOperationException("EF Micro: MicroFunctions.Like can only be used inside a LINQ query translated to SQL.");

    /// <summary>SQL <c>LIKE … ESCAPE …</c>.</summary>
    public static bool Like(string? matchExpression, string? pattern, string? escapeCharacter)
        => throw new InvalidOperationException("EF Micro: MicroFunctions.Like can only be used inside a LINQ query translated to SQL.");
}
