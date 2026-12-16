using System.Diagnostics.CodeAnalysis;

namespace Rarugitu.EfMicro.Query.Sql;

/// <summary>Gives parameters and constants that are still without a type mapping the default mapping for their CLR type.</summary>
[Experimental("EFMICRO001")]
public sealed class TypeMappingFinalizer(SqlExpressionFactory factory) : SqlExpressionVisitor
{
    protected internal override SqlExpression VisitParameter(SqlParameterExpression node) => factory.ApplyDefaultTypeMapping(node);

    protected internal override SqlExpression VisitConstant(SqlConstantExpression node) => factory.ApplyDefaultTypeMapping(node);
}
