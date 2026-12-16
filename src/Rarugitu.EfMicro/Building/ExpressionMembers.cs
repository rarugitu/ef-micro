using System.Linq.Expressions;
using System.Reflection;

namespace Rarugitu.EfMicro;

/// <summary>Parses member access lambdas used by the Fluent API.</summary>
internal static class ExpressionMembers
{
    /// <summary><c>e => e.Prop</c> → <c>Prop</c>.</summary>
    public static string GetMemberName(LambdaExpression lambda, string argumentName)
    {
        var body = StripConvert(lambda.Body);
        if (body is MemberExpression { Member: PropertyInfo or FieldInfo } member && StripConvert(member.Expression!) == lambda.Parameters[0])
        {
            return member.Member.Name;
        }

        throw new ArgumentException(
            $"The expression '{lambda}' is not a valid member access expression. It must access a property of the lambda parameter, e.g. 'e => e.Name'.",
            argumentName);
    }

    /// <summary><c>e => e.Prop</c> or <c>e => new { e.A, e.B }</c> → member names.</summary>
    public static IReadOnlyList<string> GetMemberNames(LambdaExpression lambda, string argumentName)
    {
        var body = StripConvert(lambda.Body);
        if (body is NewExpression @new)
        {
            var names = new List<string>();
            foreach (var argument in @new.Arguments)
            {
                if (StripConvert(argument) is MemberExpression { Member: PropertyInfo or FieldInfo } member && StripConvert(member.Expression!) == lambda.Parameters[0])
                {
                    names.Add(member.Member.Name);
                }
                else
                {
                    throw new ArgumentException($"The expression '{lambda}' is not a valid properties expression. Use 'e => new {{ e.A, e.B }}'.", argumentName);
                }
            }

            return names;
        }

        return [GetMemberName(lambda, argumentName)];
    }

    private static Expression StripConvert(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            expression = unary.Operand;
        }

        return expression;
    }
}
