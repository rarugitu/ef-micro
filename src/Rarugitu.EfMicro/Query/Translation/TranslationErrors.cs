using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>Builds the exceptions thrown for untranslatable query constructs (QRY-8).</summary>
internal static class TranslationErrors
{
    [ThreadStatic]
    private static int _tryDepth;

    [ThreadStatic]
    private static bool _showValues;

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

    /// <summary>
    /// The message for a final projection with client code in a query that may not run any (QRY-8). It is thrown per
    /// execution, because contexts that allow client evaluation share the plan.
    /// </summary>
    public static string ClientEvaluationNotAllowed(IReadOnlyList<string> code, string reason)
        => $"The LINQ expression '{code[0]}' could not be translated to SQL by EF Micro: {reason} "
           + "It could only run on the client, for every row the query returns, and nothing allows that here. "
           + "Compute it from the loaded rows (ToListAsync(), then LINQ to Objects), or call AllowClientEvaluation() on the query or on the context's options."
           + (code.Count == 1 ? string.Empty : $" The same applies to {string.Join(", ", code.Skip(1).Select(c => $"'{c}'"))}.");

    /// <summary>The text of <paramref name="expression"/> for a message, without the values in it unless <see cref="ShowValues"/> allows them.</summary>
    public static string Print(Expression expression) => ExpressionPrinter.Print(expression, hideValues: !_showValues);

    /// <summary>
    /// Lets messages show the values of constants, for a context with sensitive data logging (PRD §9). Plans are compiled
    /// synchronously for the context that runs the query, so the setting is per thread instead of a parameter of every
    /// translation method.
    /// </summary>
    public static ValuesScope ShowValues(bool show)
    {
        var scope = new ValuesScope(_showValues);
        _showValues = show;
        return scope;
    }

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

    public readonly struct ValuesScope(bool previous) : IDisposable
    {
        public void Dispose() => _showValues = previous;
    }
}
