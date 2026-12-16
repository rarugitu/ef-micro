using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.SqlServer.Query;

/// <summary>Renders T-SQL: brackets, <c>TOP</c>, <c>OFFSET … FETCH</c>, <c>+</c> concatenation, <c>COUNT_BIG</c>.</summary>
[Experimental("EFMICRO001")]
public class SqlServerQuerySqlGenerator : QuerySqlGenerator
{
    internal static string Bracket(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    public override string DelimitIdentifier(string identifier) => Bracket(identifier);

    /// <summary><c>DECLARE @__name_0 int = 5;</c>, like EF Core's ToQueryString for SQL Server.</summary>
    public override string GenerateParameterDeclaration(SqlParameterExpression parameter, object? value)
    {
        var mapping = parameter.TypeMapping;
        var storeType = mapping?.StoreType ?? "sql_variant";
        if (mapping is not null && mapping.StoreType.EndsWith("(max)", StringComparison.Ordinal) && value is string s && s.Length <= (mapping.IsUnicode ? 4000 : 8000))
        {
            storeType = mapping.StoreType.Replace("(max)", mapping.IsUnicode ? "(4000)" : "(8000)", StringComparison.Ordinal);
        }

        var literal = mapping?.GenerateSqlLiteral(value) ?? "NULL";
        return $"DECLARE {ParameterPrefix}{parameter.Name} {storeType} = {literal};";
    }

    protected override void GenerateTop(SelectExpression node)
    {
        if (node.Limit is not null && node.Offset is null)
        {
            Append("TOP(");
            Visit(node.Limit);
            Append(") ");
        }
    }

    protected override void GenerateOrderings(SelectExpression node)
    {
        if (node.Orderings.Count == 0 && node.Offset is not null)
        {
            // OFFSET requires ORDER BY.
            AppendLine();
            Append("ORDER BY (SELECT 1)");
            return;
        }

        base.GenerateOrderings(node);
    }

    protected override void GenerateLimitOffset(SelectExpression node)
    {
        if (node.Offset is null)
        {
            return;
        }

        AppendLine();
        Append("OFFSET ");
        Visit(node.Offset);
        Append(" ROWS");
        if (node.Limit is not null)
        {
            Append(" FETCH NEXT ");
            Visit(node.Limit);
            Append(" ROWS ONLY");
        }
    }

    protected override string GetStringConcatOperator() => "+";

    protected override SqlExpression VisitFunction(SqlFunctionExpression node)
    {
        if (node.Name == "COUNT" && node.Type == typeof(long) && node.Schema is null)
        {
            return base.VisitFunction(new SqlFunctionExpression("COUNT_BIG", node.Arguments, node.Type, node.TypeMapping, isNullable: node.IsNullable));
        }

        return base.VisitFunction(node);
    }
}
