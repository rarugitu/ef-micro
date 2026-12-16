using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>Builds the exceptions thrown for untranslatable query constructs (QRY-8).</summary>
internal static class TranslationErrors
{
    [ThreadStatic]
    private static int _tryDepth;

    /// <summary>
    /// The expression cannot be translated to SQL, with the failing sub-expression, the reason and a hint. Inside
    /// <see cref="Attempt"/> the failure is only a signal, so the message is not formatted.
    /// </summary>
    public static InvalidOperationException Untranslatable(Expression expression, string reason, string? hint = null)
        => _tryDepth > 0
            ? new InvalidOperationException(reason)
            : new InvalidOperationException(
                $"The LINQ expression '{Print(expression)}' could not be translated to SQL by EF Micro: {reason} "
                + (hint ?? "Rewrite the query in a translatable form, or evaluate on the client explicitly by calling AsEnumerable() or ToListAsync() before this part of the query."));

    public static string Print(Expression expression) => ExpressionPrinter.Print(expression);

    /// <summary>
    /// Runs a translation whose failure is expected and handled (a "try" path): errors raised meanwhile skip formatting
    /// their message. Translation is synchronous, so a thread-static depth is enough.
    /// </summary>
    public static TryScope Attempt()
    {
        _tryDepth++;
        return default;
    }

    public readonly struct TryScope : IDisposable
    {
        public void Dispose() => _tryDepth--;
    }
}
