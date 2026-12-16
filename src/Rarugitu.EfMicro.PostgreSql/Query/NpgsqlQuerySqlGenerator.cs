using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.PostgreSql.Query;

/// <summary>Renders PostgreSQL SQL: double-quoted identifiers, <c>LIMIT/OFFSET</c>, <c>LATERAL</c> joins, <c>COUNT(*)::int</c>.</summary>
[Experimental("EFMICRO001")]
public class NpgsqlQuerySqlGenerator : QuerySqlGenerator
{
    protected override SqlExpression VisitFunction(SqlFunctionExpression node)
    {
        base.VisitFunction(node);

        // COUNT returns bigint on PostgreSQL; Count() returns int.
        if (node.Name == "COUNT" && node.Schema is null && node.Type == typeof(int))
        {
            Append("::int");
        }

        return node;
    }

    protected override void GenerateApply(JoinExpression node)
    {
        Append(node.JoinType == JoinType.CrossApply ? "JOIN LATERAL " : "LEFT JOIN LATERAL ");
        Visit(node.Table);
        Append(" ON TRUE");
    }
}
