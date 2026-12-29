using System.Linq.Expressions;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Query.Translation;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// Prints LINQ expression trees for error messages and logs, NativeAOT-safe.
/// </summary>
/// <remarks>
/// <see cref="Expression.ToString"/> prints extension nodes by looking up the node type's <c>ToString</c> method through
/// reflection, which returns null (and throws <see cref="NullReferenceException"/>) when trimming removed that metadata.
/// This printer replaces every extension node by a parameter named after the node's own text, then lets the BCL print
/// the standard nodes, which needs no reflection.
/// </remarks>
internal static class ExpressionPrinter
{
    /// <summary>
    /// The text of <paramref name="expression"/> for logs: constants that could be user data print as <c>'?'</c>, like the
    /// values of parameters (DIA-1, QRY-9), objects as <c>value(Type)</c>.
    /// </summary>
    public static string PrintForLog(Expression? expression) => Print(expression, hideValues: true);

    /// <summary>The text of <paramref name="expression"/>, shortened to <paramref name="maxLength"/> characters.</summary>
    public static string Print(Expression? expression, int maxLength = 400, bool hideValues = false)
    {
        if (expression is null)
        {
            return string.Empty;
        }

        string text;
        try
        {
            expression = hideValues ? new ValueHider().Visit(expression)! : expression;
            text = expression.NodeType == ExpressionType.Extension
                ? PrintExtension(expression)
                : new ExtensionReplacer().Visit(expression)!.ToString();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // A rebuilt node rejected its placeholder (unusual node shapes): fall back to the node kind and type.
            text = $"[{expression.NodeType} of type {expression.Type.Name}]";
        }

        return text.Length > maxLength ? text[..maxLength] + "..." : text;
    }

    /// <summary>
    /// The text of an extension node: EF Micro's own nodes override <c>ToString</c> without the BCL printer; other
    /// extension nodes print as their type name (never calling their <c>ToString</c>, which may use the BCL printer).
    /// </summary>
    private static string PrintExtension(Expression node)
        => node.GetType().Assembly == typeof(ExpressionPrinter).Assembly ? node.ToString() : "[" + node.GetType().Name + "]";

    private sealed class ValueHider : ExpressionVisitor
    {
        private const string Hidden = "'?'";

        protected override Expression VisitConstant(ConstantExpression node)
            => node.Value switch
            {
                System.Reflection.MemberInfo => node,
                { } value when !ConstantParameterizer.CanCarryUserData(value) => node,
                null => node,
                ValueType or string or byte[] => Expression.Parameter(node.Type, Hidden),
                // As the BCL prints a closure; other objects could show their contents (records do).
                { } value => Expression.Parameter(node.Type, $"value({value.GetType()})"),
            };

        protected override Expression VisitExtension(Expression node)
            => node switch
            {
                ScalarBinding scalar => new ScalarBinding(new SqlValueHider().Visit(scalar.Sql), scalar.Type),
                ExecuteDeleteExpression or ExecuteUpdateExpression => base.VisitExtension(node),
                _ => node,
            };

        private sealed class SqlValueHider : SqlExpressionVisitor
        {
            protected internal override SqlExpression VisitConstant(SqlConstantExpression node)
                => !node.IsInline && ConstantParameterizer.CanCarryUserData(node.Value) ? new SqlFragmentExpression(Hidden) : node;
        }
    }

    private sealed class ExtensionReplacer : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            var type = node.Type == typeof(void) || node.Type.IsByRef ? typeof(object) : node.Type;
            return Expression.Parameter(type, PrintExtension(node));
        }
    }
}
