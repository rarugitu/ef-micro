using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.SqlServer.Storage;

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

    /// <summary>
    /// T-SQL precedence (Q-4): <c>~</c> binds tightest, then <c>* / %</c>, then unary and binary <c>+ -</c> together with
    /// <c>&amp; ^ |</c> at one level. A negative literal is a unary minus, so <c>a * -4 % b</c> could read as
    /// <c>a * -(4 % b)</c>: it is parenthesized like one.
    /// </summary>
    protected override int GetPrecedence(SqlExpression expression)
        => expression switch
        {
            SqlBinaryExpression { OperatorType: SqlBinaryOperator.BitwiseAnd or SqlBinaryOperator.BitwiseOr or SqlBinaryOperator.ExclusiveOr or SqlBinaryOperator.Add } => 60,
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.BitwiseNot } => 90,
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.Negate } => 60,
            SqlConstantExpression when IsNegativeLiteral(expression) => 60,
            _ => base.GetPrecedence(expression),
        };

    protected override string GenerateNonFiniteLiteral(double value, Rarugitu.EfMicro.Storage.TypeMapping mapping)
        => throw new InvalidOperationException(
            $"EF Micro: SQL Server's float and real types cannot hold {value.ToString(System.Globalization.CultureInfo.InvariantCulture)}, so the query cannot use it. "
            + "Test for it on the client (double.IsNaN, double.IsInfinity), or compare with a finite bound.");

    protected override SqlExpression VisitFunction(SqlFunctionExpression node)
    {
        if (node.Name == "COUNT" && node.Type == typeof(long) && node.Schema is null)
        {
            return base.VisitFunction(new SqlFunctionExpression("COUNT_BIG", node.Arguments, node.Type, node.TypeMapping, isNullable: node.IsNullable));
        }

        return base.VisitFunction(node);
    }

    /// <summary>Leaves a margin under SQL Server's 2,100 parameter limit for the other parameters of the command.</summary>
    protected override int MaxParameterCount => 2_000;

    /// <summary>
    /// Lists too large for one parameter per element are sent as one JSON array and read with OPENJSON (QRY-9).
    /// </summary>
    protected override void GenerateLargeCollectionIn(SqlParameterExpression parameter, Rarugitu.EfMicro.Storage.TypeMapping elementMapping)
    {
        var json = new SqlParameterExpression(parameter.Name + "_json", typeof(string), SqlServerTypeMappingSource.Instance.GetMapping(typeof(string)), isNullable: false);
        AddCollectionParameter(json, new CollectionParameterSource(parameter.Name, CollectionParameterKind.Json, 0, elementMapping, SkipNulls: true));
        Append("(SELECT [v].[value] FROM OPENJSON(");
        Append(ParameterPrefix);
        Append(json.Name);
        Append(") WITH ([value] ");
        Append(elementMapping.StoreType);
        Append(" '$') AS [v])");
    }

    /// <summary><c>UPDATE [o] SET [o].[X] = … FROM [Orders] AS [o] INNER JOIN … WHERE …</c> (WRT-5).</summary>
    protected override SqlExpression VisitUpdateFromQuery(UpdateFromQueryCommand node)
    {
        Append("UPDATE ");
        Append(DelimitIdentifier(node.Target.Alias!));
        AppendLine();
        Append("SET ");
        AppendList(node.Setters, s =>
        {
            Visit(s.Column);
            Append(" = ");
            Visit(s.Value);
        });
        GenerateFromClause(node.Source);
        Append(";");
        return node;
    }

    /// <summary><c>DELETE FROM [o] FROM [Orders] AS [o] INNER JOIN … WHERE …</c> (WRT-5).</summary>
    protected override SqlExpression VisitDeleteFromQuery(DeleteFromQueryCommand node)
    {
        Append("DELETE FROM ");
        Append(DelimitIdentifier(node.Target.Alias!));
        GenerateFromClause(node.Source);
        Append(";");
        return node;
    }

    private void GenerateFromClause(SelectExpression source)
    {
        AppendLine();
        Append("FROM ");
        Visit(source.Tables[0]);
        GenerateJoins(source, 1);
        if (source.Predicate is not null)
        {
            AppendLine();
            Append("WHERE ");
            Visit(source.Predicate);
        }
    }
}
