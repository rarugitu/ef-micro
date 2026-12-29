using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.SqlServer.Storage;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.SqlServer.Query;

/// <summary>T-SQL forms of LIKE escaping, string matching over columns and text conversion.</summary>
[Experimental("EFMICRO001")]
public class SqlServerSqlExpressionFactory(TypeMappingSource typeMappingSource) : SqlExpressionFactory(typeMappingSource)
{
    /// <summary>SQL Server LIKE also treats <c>[</c> as a wildcard (character ranges).</summary>
    protected override bool IsLikeWildcard(char c) => c is '%' or '_' or '[' or '\\';

    public override SqlExpression? LikeEscapeCharacter => Constant("\\", typeof(string));

    protected override TypeMapping? TextArgumentMapping(TypeMapping? mapping) => VariableLength(mapping);

    /// <summary>The variable-length type for a <c>char(n)</c> or <c>nchar(n)</c> mapping (its values are padded with blanks).</summary>
    internal static TypeMapping? VariableLength(TypeMapping? mapping) => mapping is SqlServerStringTypeMapping text ? text.VariableLength : mapping;

    /// <summary>
    /// <c>a + b</c>, with <c>a</c> cast to <c>nvarchar(max)</c> or <c>varchar(max)</c> when the text could be longer than 4,000
    /// (8,000) characters: SQL Server cuts it there, without an error, unless one side is a <c>(max)</c> type.
    /// </summary>
    protected override SqlExpression Concat(SqlExpression left, SqlExpression right)
    {
        var joined = (SqlBinaryExpression)base.Concat(left, right);
        var unicode = IsUnicode(joined.Left) || IsUnicode(joined.Right);
        if (MaxLength(joined.Left) is not { } leftLength || MaxLength(joined.Right) is not { } rightLength
            || leftLength + rightLength <= (unicode ? 4000 : 8000))
        {
            return joined;
        }

        var max = new SqlServerStringTypeMapping(unicode ? "nvarchar(max)" : "varchar(max)", unicode, size: null);
        return new SqlBinaryExpression(SqlBinaryOperator.Add, Convert(joined.Left, typeof(string), max), joined.Right, typeof(string), max);
    }

    /// <summary>The length a text can have, or <see langword="null"/> when its SQL type is a <c>(max)</c> type.</summary>
    private static int? MaxLength(SqlExpression text)
    {
        switch (text)
        {
            case SqlConstantExpression { Value: string value } when value.Length <= Limit(text):
                return value.Length;
            case ColumnExpression or SqlUnaryExpression { OperatorType: SqlUnaryOperator.Convert }:
                return text.TypeMapping is SqlServerStringTypeMapping mapping ? mapping.Size : Limit(text);
            case SqlBinaryExpression { OperatorType: SqlBinaryOperator.Add } joined:
                return MaxLength(joined.Left) + MaxLength(joined.Right);
            case SqlFunctionExpression { Name: "UPPER" or "LOWER" or "LTRIM" or "RTRIM" or "SUBSTRING", Arguments: [var argument, ..] }:
                return MaxLength(argument);
            case SqlFunctionExpression { Name: "COALESCE", Arguments: { } arguments }:
                return Longest(arguments);
            case CaseExpression @case:
                return Longest(@case.WhenClauses.Select(c => c.Result).Concat(@case.ElseResult is { } elseResult ? [elseResult] : []));
            default:
                // A parameter is sent with this length whatever its value (as (max) when it is longer).
                return Limit(text);
        }

        static int Limit(SqlExpression text) => IsUnicode(text) ? 4000 : 8000;

        static int? Longest(IEnumerable<SqlExpression> texts)
        {
            var longest = 0;
            foreach (var text in texts)
            {
                if (MaxLength(text) is not { } length)
                {
                    return null;
                }

                longest = Math.Max(longest, length);
            }

            return longest;
        }
    }

    private static bool IsUnicode(SqlExpression text) => text.TypeMapping is not SqlServerStringTypeMapping { IsUnicode: false };

    /// <summary><c>CHARINDEX(value, x) > 0 OR value LIKE N''</c>: an empty value is contained in every string.</summary>
    public override SqlExpression StringContains(SqlExpression instance, SqlExpression value)
        => OrElse(
            GreaterThan(Function("CHARINDEX", [value, instance], typeof(int)), Constant(0, typeof(int))),
            Like(value, Constant(string.Empty, typeof(string), value.TypeMapping)));

    public override SqlExpression StringStartsWith(SqlExpression instance, SqlExpression value)
        => Equal(Function("LEFT", [instance, Function("LEN", [value], typeof(int))], typeof(string), instance.TypeMapping), value);

    public override SqlExpression StringEndsWith(SqlExpression instance, SqlExpression value)
        => Equal(Function("RIGHT", [instance, Function("LEN", [value], typeof(int))], typeof(string), instance.TypeMapping), value);

    /// <summary>MIN and MAX do not accept <c>bit</c>: a boolean is aggregated as <c>tinyint</c> and cast back.</summary>
    public override SqlExpression MinMax(string function, SqlExpression operand, Type resultType)
    {
        operand = ApplyDefaultTypeMapping(operand);
        if (!IsStoredBoolean(operand))
        {
            return base.MinMax(function, operand, resultType);
        }

        var tinyint = TypeMappingSource.GetMapping(typeof(byte));
        var aggregate = Function(function, [Convert(operand, typeof(byte), tinyint)], typeof(byte?), tinyint);
        return Convert(aggregate, resultType, operand.TypeMapping);
    }

    /// <summary><c>SUM</c> of <c>real</c> values is a <c>float</c>: it is cast back to the type of the result.</summary>
    public override SqlExpression Sum(SqlExpression operand, Type resultType)
    {
        var sum = base.Sum(operand, resultType);
        return sum.TypeMapping is { } mapping && mapping.ProviderClrType == typeof(float) ? Convert(sum, resultType, mapping) : sum;
    }

    /// <summary>A <c>ulong</c> is a <c>decimal(20,0)</c>, whose quotient has a fraction: <c>ROUND(a / b, 0, 1)</c> truncates it.</summary>
    protected override SqlExpression Divide(SqlExpression left, SqlExpression right, Type resultType)
    {
        var quotient = base.Divide(left, right, resultType);
        return IsDecimalInteger(quotient) ? Truncate(quotient) : quotient;
    }

    /// <summary>SQL Server has no interval type: <c>datetime2</c> and <c>time</c> do not add or subtract.</summary>
    public override SqlExpression? DateArithmetic(SqlBinaryOperator operatorType, SqlExpression left, SqlExpression right, Type resultType) => null;

    /// <summary><c>DATEDIFF_BIG(microsecond, earlier, later) / 1e6</c>.</summary>
    public override SqlExpression DateDifferenceSeconds(SqlExpression later, SqlExpression earlier)
    {
        var (l, e) = (ApplyDefaultTypeMapping(later), ApplyDefaultTypeMapping(earlier));
        var mapping = l.TypeMapping ?? e.TypeMapping;
        return Microseconds(ApplyTypeMapping(e, mapping), ApplyTypeMapping(l, mapping));
    }

    /// <summary>A <c>time</c> value in seconds: <c>DATEDIFF_BIG(microsecond, '00:00:00', x) / 1e6</c>.</summary>
    public override SqlExpression IntervalSeconds(SqlExpression interval)
    {
        interval = ApplyDefaultTypeMapping(interval);
        return Microseconds(InlineConstant(TimeSpan.Zero, typeof(TimeSpan), interval.TypeMapping), interval);
    }

    private SqlExpression Microseconds(SqlExpression from, SqlExpression to)
    {
        var doubleMapping = TypeMappingSource.GetMapping(typeof(double));
        var microseconds = Function("DATEDIFF_BIG", [Fragment("microsecond"), from, to], typeof(long));
        return MakeBinary(SqlBinaryOperator.Divide, Convert(microseconds, typeof(double), doubleMapping), Constant(1_000_000d, typeof(double), doubleMapping), typeof(double));
    }

    public override SqlExpression CharFromCode(SqlExpression code, Type type, TypeMapping charMapping)
        => Function("NCHAR", [code], type, charMapping);

    public override bool CastTruncatesFractions => true;

    public override SqlExpression Truncate(SqlExpression operand)
    {
        operand = ApplyDefaultTypeMapping(operand);
        return Function("ROUND", [operand, Constant(0, typeof(int)), Constant(1, typeof(int))], operand.Type, operand.TypeMapping);
    }

    public override SqlExpression RoundToWhole(SqlExpression operand)
    {
        operand = ApplyDefaultTypeMapping(operand);
        return Function("ROUND", [Widen(operand), Constant(0, typeof(int))], operand.Type, operand.TypeMapping);
    }

    /// <summary>
    /// <c>x + 0.0</c> for a decimal: <c>ROUND</c> returns the type of its argument, so 999.99 of a <c>decimal(5,2)</c>
    /// overflowed when rounded to 1000.00. The sum has one more digit and the same scale.
    /// </summary>
    internal static SqlExpression Widen(SqlExpression value)
        => value.TypeMapping?.ProviderClrType == typeof(decimal)
            ? new SqlTemplateExpression("{0} + 0.0", [value], value.Type, value.TypeMapping, SqlNullability.IsNullable(value))
            : value;

    public override SqlExpression CharCode(SqlExpression operand, Type type)
        => Function("UNICODE", [operand], type, TypeMappingSource.GetMapping(typeof(int)));

    public override SqlExpression ToText(SqlExpression operand)
        => Convert(operand, typeof(string), TypeMappingSource.GetMapping(typeof(string)));
}
