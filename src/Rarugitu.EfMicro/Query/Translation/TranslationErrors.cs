using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>Builds the exceptions thrown for untranslatable or not-yet-implemented query constructs (QRY-8).</summary>
internal static class TranslationErrors
{
    /// <summary>The expression cannot be translated to SQL, with the failing sub-expression, the reason and a hint.</summary>
    public static InvalidOperationException Untranslatable(Expression expression, string reason, string? hint = null)
        => new(
            $"The LINQ expression '{Print(expression)}' could not be translated to SQL by EF Micro: {reason} "
            + (hint ?? "Rewrite the query in a translatable form, or evaluate on the client explicitly by calling AsEnumerable() or ToListAsync() before this part of the query."));

    /// <summary>The construct is in V1 scope but is not implemented yet.</summary>
    public static NotImplementedException NotImplemented(string feature, string requirementId)
        => new($"EF Micro: {feature} not implemented yet ({requirementId}).");

    public static string Print(Expression expression)
    {
        var text = expression.ToString();
        return text.Length > 400 ? text[..400] + "..." : text;
    }
}
