using System.Diagnostics.CodeAnalysis;

namespace Rarugitu.EfMicro.Query.Sql;

/// <summary>Whether a SQL expression can evaluate to NULL (QRY-7). Conservative: unknown nodes are nullable.</summary>
[Experimental("EFMICRO001")]
public static class SqlNullability
{
    public static bool IsNullable(SqlExpression expression)
        => expression switch
        {
            ColumnExpression column => column.IsNullable,
            SqlParameterExpression parameter => parameter.IsNullable,
            SqlConstantExpression constant => constant.Value is null,
            SqlBinaryExpression { IsCondition: false } binary => IsNullable(binary.Left) || IsNullable(binary.Right),
            SqlBinaryExpression binary => IsNullable(binary.Left) || IsNullable(binary.Right),
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.IsNull or SqlUnaryOperator.IsNotNull } => false,
            SqlUnaryExpression unary => IsNullable(unary.Operand),
            SqlFunctionExpression function => function.IsNullable,
            SqlTemplateExpression template => template.IsNullable,
            CaseExpression @case => @case.ElseResult is null || IsNullable(@case.ElseResult) || @case.WhenClauses.Any(c => IsNullable(c.Result)),
            LikeExpression like => IsNullable(like.Match) || IsNullable(like.Pattern),
            InExpression { ValuesParameter: not null } @param => !@param.IsNegated && IsNullable(@param.Item),
            InExpression @in => IsNullable(@in.Item) || (@in.Values?.Any(IsNullable) ?? false),
            ExistsExpression => false,
            _ => true,
        };
}
