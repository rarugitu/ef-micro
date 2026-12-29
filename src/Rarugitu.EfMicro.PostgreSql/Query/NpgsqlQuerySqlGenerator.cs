using System.Collections;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Npgsql;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.PostgreSql.Storage;
using Rarugitu.EfMicro.Storage;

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

    /// <summary>PostgreSQL's <c>^</c> is exponentiation: integer XOR is <c>#</c> (Q-5).</summary>
    protected override string GetOperator(SqlBinaryExpression node)
        => node.OperatorType == SqlBinaryOperator.ExclusiveOr ? "#" : base.GetOperator(node);

    protected override void GenerateApply(JoinExpression node)
    {
        Append(node.JoinType == JoinType.CrossApply ? "JOIN LATERAL " : "LEFT JOIN LATERAL ");
        Visit(node.Table);
        Append(" ON TRUE");
    }

    /// <summary>Collections are sent as one array parameter: the SQL text does not depend on the values (QRY-9).</summary>
    public override bool RequiresCollectionValues => false;

    /// <summary>
    /// <c>x = ANY (@p)</c> with C# null semantics (QRY-7): a null <c>x</c> matches when the list holds null, and the
    /// negated form ignores nulls in the list.
    /// </summary>
    protected override void GenerateInParameter(InExpression node)
    {
        var parameter = node.ValuesParameter!;
        var mapping = parameter.TypeMapping ?? throw new InvalidOperationException($"EF Micro: the collection parameter '{parameter.Name}' has no type mapping.");
        AddCollectionParameter(parameter, new CollectionParameterSource(parameter.Name, CollectionParameterKind.Array, 0, mapping, SkipNulls: false));
        var array = mapping is NpgsqlStringTypeMapping { IsUntyped: true }
            ? $"CAST({ParameterPrefix}{parameter.Name} AS {mapping.StoreType}[])"
            : ParameterPrefix + parameter.Name;
        var nullable = SqlNullability.IsNullable(node.Item);
        if (!node.IsNegated)
        {
            if (nullable)
            {
                Append("(");
            }

            VisitInItem(node.Item);
            Append(" = ANY (" + array + ")");
            if (nullable)
            {
                Append(" OR (");
                VisitInItem(node.Item);
                Append(" IS NULL AND array_position(" + array + ", NULL) IS NOT NULL))");
            }

            return;
        }

        if (nullable)
        {
            Append("((");
        }

        VisitInItem(node.Item);
        Append(" <> ALL (array_remove(" + array + ", NULL))");
        if (nullable)
        {
            Append(" AND ");
            VisitInItem(node.Item);
            Append(" IS NOT NULL) OR (");
            VisitInItem(node.Item);
            Append(" IS NULL AND array_position(" + array + ", NULL) IS NULL))");
        }
    }

    /// <summary>Creates a typed array parameter (Npgsql infers <c>integer[]</c>, <c>text[]</c>, ...) from the collection's provider values.</summary>
    public override DbParameter CreateCollectionParameter(DbCommand command, string name, CollectionParameterSource source, object? value)
    {
        var mapping = source.ElementMapping;
        var values = new List<object?>();
        if (value is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                values.Add(mapping.ToProviderValue(item));
            }
        }

        object array = mapping.ProviderClrType switch
        {
            var t when t == typeof(string) => values.Select(v => (string?)v).ToArray(),
            var t when t == typeof(int) => ToArray<int>(values),
            var t when t == typeof(long) => ToArray<long>(values),
            var t when t == typeof(short) => ToArray<short>(values),
            var t when t == typeof(uint) => ToArray<uint>(values), // xid (xmin): other uint values are stored as bigint
            var t when t == typeof(byte) => values.Select(v => v is null ? (short?)null : (byte)v).ToArray(),
            var t when t == typeof(bool) => ToArray<bool>(values),
            var t when t == typeof(decimal) => ToArray<decimal>(values),
            var t when t == typeof(double) => ToArray<double>(values),
            var t when t == typeof(float) => ToArray<float>(values),
            var t when t == typeof(Guid) => ToArray<Guid>(values),
            var t when t == typeof(DateTime) => ToArray<DateTime>(values),
            var t when t == typeof(DateTimeOffset) => values.Select(v => v is null ? (DateTimeOffset?)null : ((DateTimeOffset)v).ToUniversalTime()).ToArray(),
            var t when t == typeof(DateOnly) => ToArray<DateOnly>(values),
            var t when t == typeof(TimeOnly) => ToArray<TimeOnly>(values),
            var t when t == typeof(TimeSpan) => ToArray<TimeSpan>(values),
            var t when t == typeof(char) => values.Select(v => v is null ? null : v.ToString()).ToArray(),
            var t when t == typeof(byte[]) => values.Select(v => (byte[]?)v).ToArray(),
            var t => throw new NotSupportedException(
                $"EF Micro: local collections of '{t.Name}' cannot be sent to PostgreSQL as an array parameter; use a collection of a primitive type."),
        };

        var parameter = (NpgsqlParameter)command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = array;
        // Arrays have the element's column type (S-3: citext compares case-insensitively, jsonb is not text, timestamp is
        // not timestamptz). Untyped elements are sent as text[] and cast to the column's array type in the SQL.
        if (mapping is INpgsqlTypedMapping { NpgsqlDbType: { } elementType } && elementType != NpgsqlTypes.NpgsqlDbType.Unknown)
        {
            parameter.NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Array | elementType;
        }

        return parameter;
    }

    private static T?[] ToArray<T>(List<object?> values)
        where T : struct
        => values.Select(v => v is null ? (T?)null : (T)v).ToArray();

    /// <summary>Array parameters are shown as PostgreSQL array literals in ToQueryString (QRY-11).</summary>
    public override string GenerateParameterDeclaration(SqlParameterExpression parameter, object? value)
    {
        if (value is IEnumerable enumerable and not string and not byte[])
        {
            var items = enumerable.Cast<object?>()
                .Select(v => v is null ? "NULL" : Convert.ToString(parameter.TypeMapping?.ToProviderValue(v) ?? v, CultureInfo.InvariantCulture))
                .ToList();
            return $"-- {ParameterPrefix}{parameter.Name}='{EscapeForLineComment("{" + string.Join(",", items) + "}")}'";
        }

        return base.GenerateParameterDeclaration(parameter, value);
    }
}
