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
        // Declared with the type the parameter is sent with (S-3), which is not always the column's.
        var mapping = parameter.TypeMapping;
        var storeType = mapping?.StoreType ?? "sql_variant";
        if (mapping is ISqlServerDeclaredType declared)
        {
            storeType = declared.DeclaredStoreType(mapping.ToProviderValue(value));
        }
        else if (mapping is SqlServerDecimalTypeMapping decimalMapping && mapping.ToProviderValue(value) is decimal number)
        {
            var (precision, scale) = decimalMapping.ParameterFacets(number);
            storeType = $"decimal({precision},{scale})";
        }
        else if (Rarugitu.EfMicro.Storage.StoreTypeName.Parse(storeType).BaseName is { } baseName && baseName is "time" or "datetimeoffset" or "datetime2")
        {
            // Sent with 7 fractional digits whatever the column's precision.
            storeType = baseName;
        }

        var literal = mapping?.GenerateSqlLiteral(value) ?? "NULL";
        return $"DECLARE {ParameterPrefix}{parameter.Name} {storeType} = {literal};";
    }

    /// <summary>
    /// <c>CAST(x AS decimal(p,s))</c>. A C# <c>(decimal)x</c> has no precision or scale, and the default <c>decimal(18,2)</c>
    /// would silently drop digits (S-3): integers are cast to a decimal with no scale that holds every value of their
    /// type, floating-point values to <c>decimal(38,18)</c> (values of 10^20 or more fail with an overflow error).
    /// </summary>
    protected override void GenerateConvert(SqlUnaryExpression node)
    {
        if (node.TypeMapping is SqlServerDecimalTypeMapping mapping
            && ReferenceEquals(mapping, SqlServerTypeMappingSource.Instance.FindMapping(typeof(decimal)))
            && DecimalCastType(Nullable.GetUnderlyingType(node.Operand.Type) ?? node.Operand.Type) is { } storeType)
        {
            Append("CAST(");
            Visit(node.Operand);
            Append(" AS ");
            Append(storeType);
            Append(")");
            return;
        }

        base.GenerateConvert(node);
    }

    private static string? DecimalCastType(Type operandType)
        => operandType switch
        {
            _ when operandType == typeof(byte) || operandType == typeof(sbyte) => "decimal(3,0)",
            _ when operandType == typeof(short) || operandType == typeof(ushort) => "decimal(5,0)",
            _ when operandType == typeof(int) || operandType == typeof(uint) => "decimal(10,0)",
            _ when operandType == typeof(long) => "decimal(19,0)",
            _ when operandType == typeof(ulong) => "decimal(20,0)",
            _ when operandType == typeof(float) || operandType == typeof(double) => "decimal(38,18)",
            _ => null,
        };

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
