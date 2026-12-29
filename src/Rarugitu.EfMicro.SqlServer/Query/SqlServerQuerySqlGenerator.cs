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
    /// type, floating-point values and text to <c>decimal(38,18)</c> (values of 10^20 or more fail with an overflow error).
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
            _ when operandType == typeof(float) || operandType == typeof(double) || operandType == typeof(string) => "decimal(38,18)",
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
            Append("ORDER BY ");
            AppendAnyOrder(node);
            return;
        }

        if (node.Orderings.Count == 0)
        {
            return;
        }

        // SQL Server rejects an ORDER BY with a constant ("CASE WHEN 0 = 1 …" counts as one) or with the same expression
        // twice. Neither changes the order, so they are left out.
        var start = Sql.Length;
        AppendLine();
        Append("ORDER BY ");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ordering in node.Orderings)
        {
            var itemStart = Sql.Length;
            if (seen.Count > 0)
            {
                Append(", ");
            }

            var expressionStart = Sql.Length;
            Visit(ordering.Expression);
            var text = Sql.ToString(expressionStart, Sql.Length - expressionStart);

            // A value made only of literals and parameters names no column. IN is judged by its text: an empty list is 0 = 1.
            if ((IsMadeOfValues(ordering.Expression) && !text.Contains('[', StringComparison.Ordinal)) || !seen.Add(text))
            {
                Sql.Length = itemStart;
            }
            else if (!ordering.IsAscending)
            {
                Append(" DESC");
            }
        }

        if (seen.Count == 0)
        {
            if (node.IsDistinct && node.Offset is null)
            {
                Sql.Length = start;
            }
            else
            {
                AppendAnyOrder(node);
            }
        }
    }

    /// <summary>
    /// An ORDER BY item for rows in no particular order. With DISTINCT it must be in the select list, so its first column is
    /// used there: the rows are sorted to find the distinct ones anyway.
    /// </summary>
    private void AppendAnyOrder(SelectExpression node) => Append(node.IsDistinct ? "1" : "(SELECT 1)");

    private static bool IsMadeOfValues(SqlExpression? expression)
        => expression switch
        {
            null or SqlConstantExpression or SqlParameterExpression => true,
            InExpression { Subquery: null } => true,
            SqlUnaryExpression unary => IsMadeOfValues(unary.Operand),
            SqlBinaryExpression binary => IsMadeOfValues(binary.Left) && IsMadeOfValues(binary.Right),
            CaseExpression @case => IsMadeOfValues(@case.Operand) && IsMadeOfValues(@case.ElseResult)
                && @case.WhenClauses.All(c => IsMadeOfValues(c.Test) && IsMadeOfValues(c.Result)),
            _ => false,
        };

    protected override SqlExpression VisitProjection(ProjectionExpression node)
        => base.VisitProjection(NeedsType(node.Expression, isOnlyValue: true) ? new ProjectionExpression(WithType(node.Expression), node.Alias) : node);

    /// <summary>
    /// <c>CASE … ELSE CASE … END END</c> is written as one CASE (SQL Server allows 10 levels), and literals that decide the
    /// type of the result are cast to it.
    /// </summary>
    protected override SqlExpression VisitCase(CaseExpression node)
    {
        var clauses = node.WhenClauses.ToList();
        var elseResult = node.ElseResult;
        while (node.Operand is null && elseResult is CaseExpression { Operand: null } nested)
        {
            clauses.AddRange(nested.WhenClauses);
            elseResult = nested.ElseResult;
        }

        var onlyLiterals = clauses.Select(c => c.Result).Append(elseResult).All(r => r is null or SqlConstantExpression);
        SqlExpression? Typed(SqlExpression? result) => NeedsType(result, onlyLiterals) ? WithType(result!) : result;
        base.VisitCase(new CaseExpression(
            node.Operand,
            clauses.Select(c => new CaseWhenClause(c.Test, Typed(c.Result)!)).ToList(),
            Typed(elseResult),
            node.Type,
            node.TypeMapping));
        return node;
    }

    /// <summary>
    /// Whether a number literal must be cast to have its type: SQL Server reads <c>1</c> as an <c>int</c>, which SqlClient
    /// does not return as a byte, short or long (a float is written with a cast). A long needs it only when no other value makes the result a bigint.
    /// </summary>
    private static bool NeedsType(SqlExpression? expression, bool isOnlyValue)
        => expression is SqlConstantExpression { Value: not null, TypeMapping.ProviderClrType: var type }
           && (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
               || (type == typeof(long) && isOnlyValue));

    private static SqlUnaryExpression WithType(SqlExpression literal) => new(SqlUnaryOperator.Convert, literal, literal.Type, literal.TypeMapping);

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

        if (node.Name is "SUM" or "MIN" or "MAX" && node.Schema is null && node.Arguments is [var argument] && NeedsType(argument, isOnlyValue: true))
        {
            return base.VisitFunction(node.Update([WithType(argument)]));
        }

        return base.VisitFunction(node);
    }

    /// <summary>Leaves a margin under SQL Server's 2,100 parameter limit for the other parameters of the command.</summary>
    protected override int MaxParameterCount => 2_000;

    /// <summary>
    /// Lists too large for one parameter per element are sent as one JSON array and read with OPENJSON (QRY-9). The
    /// values are read with a type that keeps them as sent (Q-13): decimals with the facets of the list's values (like
    /// scalar parameters, S-3), text and binary values at any length, date/time types with 7 fractional digits, <c>datetime</c>/<c>smalldatetime</c> through
    /// <c>datetime2</c> then cast (their conversion from text rejects 7 digits).
    /// </summary>
    protected override void GenerateLargeCollectionIn(SqlParameterExpression parameter, Rarugitu.EfMicro.Storage.TypeMapping elementMapping)
    {
        var json = new SqlParameterExpression(parameter.Name + "_json", typeof(string), SqlServerTypeMappingSource.Instance.GetMapping(typeof(string)), isNullable: false);
        AddCollectionParameter(json, new CollectionParameterSource(parameter.Name, CollectionParameterKind.Json, 0, elementMapping, SkipNulls: true));
        var (valueType, castType) = JsonValueType(elementMapping, ParameterValues?.GetValueOrDefault(parameter.Name));
        Append(castType is null ? "(SELECT [v].[value] FROM OPENJSON(" : $"(SELECT CAST([v].[value] AS {castType}) FROM OPENJSON(");
        Append(ParameterPrefix);
        Append(json.Name);
        Append(") WITH ([value] ");
        Append(valueType);
        Append(" '$') AS [v])");
    }

    /// <summary>
    /// ExecuteUpdate/ExecuteDelete select <c>@@ROWCOUNT</c>: the ADO.NET count includes rows changed by triggers and is -1
    /// under <c>SET NOCOUNT ON</c>.
    /// </summary>
    public override bool WriteCommandsSelectRowCount => true;

    /// <summary>The SQL text of a JSON list of decimals depends on its values' facets: they are part of the cache key.</summary>
    public override string? GetCollectionShapeKey(IReadOnlyList<SqlParameterExpression> collectionParameters, IReadOnlyDictionary<string, object?> parameterValues, int otherParameterCount)
    {
        var key = base.GetCollectionShapeKey(collectionParameters, parameterValues, otherParameterCount);
        if (key is null || !key.Contains('J', StringComparison.Ordinal))
        {
            return key;
        }

        foreach (var parameter in collectionParameters)
        {
            if (parameter.TypeMapping is SqlServerDecimalTypeMapping mapping)
            {
                key += JsonValueType(mapping, parameterValues.GetValueOrDefault(parameter.Name)).ValueType + ";";
            }
        }

        return key;
    }

    private static (string ValueType, string? CastType) JsonValueType(Rarugitu.EfMicro.Storage.TypeMapping mapping, object? values)
    {
        if (mapping is SqlServerDecimalTypeMapping decimalMapping)
        {
            var scale = mapping.Scale ?? 0;
            var integerDigits = (mapping.Precision ?? 18) - scale;
            if (values is System.Collections.IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                {
                    if (mapping.ToProviderValue(item) is decimal value)
                    {
                        var (p, s) = decimalMapping.ParameterFacets(value);
                        scale = Math.Max(scale, s);
                        integerDigits = Math.Max(integerDigits, p - s);
                    }
                }
            }

            scale = Math.Min(scale, 38 - Math.Min(integerDigits, 38));
            return ($"decimal({Math.Min(38, integerDigits + scale)},{scale})", null);
        }

        if (mapping is SqlServerDateTimeTypeMapping { IsLegacyType: true })
        {
            return ("datetime2", mapping.StoreType);
        }

        if (mapping is SqlServerDateTimeTypeMapping dateTime)
        {
            return (dateTime.DeclaredStoreType(null), null);
        }

        // The column's length would cut longer values, which then match ("abcdeX" read as nvarchar(5) is "abcde").
        if (mapping.ProviderClrType == typeof(string))
        {
            return (mapping.IsUnicode ? "nvarchar(max)" : "varchar(max)", null);
        }

        if (mapping.ProviderClrType == typeof(byte[]))
        {
            return ("varbinary(max)", null);
        }

        var name = Rarugitu.EfMicro.Storage.StoreTypeName.Parse(mapping.StoreType);
        return name.BaseName switch
        {
            "time" or "datetime2" or "datetimeoffset" => (name.BaseName, null),
            _ => (mapping.StoreType, null),
        };
    }

    /// <summary><c>UPDATE [o] SET [o].[X] = … FROM [Orders] AS [o] INNER JOIN … WHERE …; SELECT @@ROWCOUNT;</c> (WRT-5).</summary>
    protected override SqlExpression VisitUpdateFromQuery(UpdateFromQueryCommand node)
    {
        GenerateTags(node.Source);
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
        AppendSelectRowCount();
        return node;
    }

    /// <summary><c>DELETE FROM [o] FROM [Orders] AS [o] INNER JOIN … WHERE …; SELECT @@ROWCOUNT;</c> (WRT-5).</summary>
    protected override SqlExpression VisitDeleteFromQuery(DeleteFromQueryCommand node)
    {
        GenerateTags(node.Source);
        Append("DELETE FROM ");
        Append(DelimitIdentifier(node.Target.Alias!));
        GenerateFromClause(node.Source);
        Append(";");
        AppendSelectRowCount();
        return node;
    }

    private void AppendSelectRowCount()
    {
        AppendLine();
        Append("SELECT @@ROWCOUNT;");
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
