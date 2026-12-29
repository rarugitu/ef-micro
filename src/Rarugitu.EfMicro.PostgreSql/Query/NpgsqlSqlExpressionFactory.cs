using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.PostgreSql.Storage;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.PostgreSql.Query;

/// <summary>PostgreSQL's integer division of <c>ulong</c> values, and date and time arithmetic independent of the session's time zone.</summary>
[Experimental("EFMICRO001")]
internal sealed class NpgsqlSqlExpressionFactory(TypeMappingSource typeMappingSource) : SqlExpressionFactory(typeMappingSource)
{
    /// <summary>A <c>ulong</c> is a <c>numeric(20,0)</c>, whose quotient has a fraction: <c>div(a, b)</c> is the exact integer quotient.</summary>
    protected override SqlExpression Divide(SqlExpression left, SqlExpression right, Type resultType)
    {
        var quotient = MakeBinary(SqlBinaryOperator.Divide, left, right, resultType);
        return IsDecimalInteger(quotient) ? Function("div", [quotient.Left, quotient.Right], resultType, quotient.TypeMapping) : quotient;
    }

    /// <summary>
    /// Interval arithmetic with .NET's results. <c>date - date</c> is an integer, so <c>date</c> operands are used as
    /// <c>timestamp</c>. The days of an interval are calendar days of the session's time zone when added to a
    /// <c>timestamptz</c>, and a <c>timestamptz</c> mixed with a <c>timestamp</c> is converted to that zone, so both are
    /// computed on the UTC date and time.
    /// </summary>
    public override SqlExpression? DateArithmetic(SqlBinaryOperator operatorType, SqlExpression left, SqlExpression right, Type resultType)
    {
        if (IsTimeSpan(left.Type))
        {
            return base.DateArithmetic(operatorType, left, right, resultType);
        }

        if (IsTimeSpan(right.Type))
        {
            left = AsTimestamp(ApplyDefaultTypeMapping(left));
            return NpgsqlTypeMappingSource.IsTimestampTz(left.TypeMapping)
                ? AddInUtc(left, ApplyDefaultTypeMapping(right), operatorType == SqlBinaryOperator.Add ? "+ {1}" : "- {1}")
                : base.DateArithmetic(operatorType, left, right, resultType);
        }

        // A captured value has the type of the column it is subtracted from (or that is subtracted from it).
        var mapping = left.TypeMapping ?? right.TypeMapping;
        left = AsTimestamp(ApplyDefaultTypeMapping(ApplyTypeMapping(left, mapping)));
        right = AsTimestamp(ApplyDefaultTypeMapping(ApplyTypeMapping(right, mapping)));
        var (leftIsInstant, rightIsInstant) = (NpgsqlTypeMappingSource.IsTimestampTz(left.TypeMapping), NpgsqlTypeMappingSource.IsTimestampTz(right.TypeMapping));
        if (leftIsInstant != rightIsInstant)
        {
            left = leftIsInstant ? UtcTime(left) : left;
            right = rightIsInstant ? UtcTime(right) : right;
        }

        return base.DateArithmetic(operatorType, left, right, resultType);
    }

    /// <summary><c>(x AT TIME ZONE 'UTC' + interval) AT TIME ZONE 'UTC'</c>: <paramref name="change"/> is <c>+ {1}</c>, <c>+ make_interval(days => {1})</c>, …</summary>
    internal static SqlExpression AddInUtc(SqlExpression instant, SqlExpression amount, string change)
        => new SqlTemplateExpression(
            "({0} AT TIME ZONE 'UTC' " + change + ") AT TIME ZONE 'UTC'",
            [instant, amount],
            instant.Type,
            instant.TypeMapping,
            SqlNullability.IsNullable(instant) || SqlNullability.IsNullable(amount));

    /// <summary>The UTC date and time of a <c>timestamptz</c>.</summary>
    private static SqlTemplateExpression UtcTime(SqlExpression instant)
        => new("{0} AT TIME ZONE 'UTC'", [instant], instant.Type, NpgsqlDateTimeTypeMapping.AnyKindTimestamp, SqlNullability.IsNullable(instant));

    /// <summary>
    /// A <c>date</c> operand as a <c>timestamp</c>; other operands unchanged. A captured value is sent as a
    /// <c>timestamp</c> itself, so that its time counts.
    /// </summary>
    private SqlExpression AsTimestamp(SqlExpression operand)
        => !NpgsqlTypeMappingSource.IsDate(operand.TypeMapping)
            ? operand
            : operand switch
            {
                SqlParameterExpression parameter => parameter.WithTypeMapping(NpgsqlDateTimeTypeMapping.AnyKindTimestamp),
                SqlConstantExpression constant => constant.WithTypeMapping(NpgsqlDateTimeTypeMapping.AnyKindTimestamp),
                _ => Convert(operand, operand.Type, NpgsqlDateTimeTypeMapping.AnyKindTimestamp),
            };

    private static bool IsTimeSpan(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(TimeSpan);
}
