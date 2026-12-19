using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// S-5: sends the values of constants as parameters instead of SQL literals, so a value never becomes SQL text
/// (whatever the database's string-escaping settings) and is masked in logs and traces like any other parameter.
/// Applies to constants whose value could carry user data: strings, characters, binary, date/time values, <see cref="Guid"/>
/// and <see langword="decimal"/> (including <c>Expression.Constant(userInput)</c> built at run time and folded
/// <c>new DateTime(...)</c>). Null, booleans, integers, floating-point numbers, enums (numbers or names, which come from code),
/// the empty string and constants the translator adds itself (<see cref="SqlConstantExpression.IsInline"/>, LIKE escape
/// characters) stay literals.
/// </summary>
/// <remarks>
/// Runs on the final SQL (after type mapping and provider post-processing), so each parameter has the constant's
/// inferred mapping (a string compared with a <c>varchar</c> column is sent as <c>varchar</c>). Constants are still part
/// of the query shape, so a plan's parameters always carry the values it was compiled for: each is a runtime parameter
/// with a fixed value. Equal constants (same value and mapping) share one parameter, so an expression repeated in
/// SELECT and GROUP BY stays identical text. A list of constants (<c>new[] { "a", "b" }.Contains(x)</c>) becomes one
/// collection parameter, rendered like a captured list (so long lists do not hit SQL Server's parameter limit), unless
/// <paramref name="collections"/> is <see langword="false"/> (SQL generated once, without values).
/// </remarks>
internal sealed class ConstantParameterizer(QueryCompilationContext context, bool collections = true) : SqlExpressionVisitor
{
    private readonly Dictionary<ConstantKey, SqlParameterExpression> _parameters = new();

    protected internal override SqlExpression VisitConstant(SqlConstantExpression node)
    {
        if (!ShouldParameterize(node))
        {
            return node;
        }

        var key = new ConstantKey(node.Value!, node.Type, node.TypeMapping!);
        if (!_parameters.TryGetValue(key, out var parameter))
        {
            parameter = context.AddConstantParameter(node.Value!, node.Type, node.TypeMapping);
            _parameters[key] = parameter;
        }

        return parameter;
    }

    protected internal override SqlExpression VisitIn(InExpression node)
    {
        // A negated list keeps SQL's NOT IN semantics: a collection parameter would be rendered with C# null semantics.
        if (!collections
            || node.IsNegated
            || node.Values is not { Count: > 0 } values
            || values[0] is not SqlConstantExpression { TypeMapping: { } mapping } first
            || !values.All(v => v is SqlConstantExpression { Value: not null, IsInline: false } constant
                                && ReferenceEquals(constant.TypeMapping, mapping) && constant.Type == first.Type
                                && (constant.Value is "" || ShouldParameterize(constant))))
        {
            return base.VisitIn(node);
        }

        var items = values.Select(v => ((SqlConstantExpression)v).Value).ToArray();

        var parameter = context.AddConstantParameter(items, first.Type, mapping);
        return new InExpression(Visit(node.Item), null, parameter, null, node.TypeMapping, node.IsNegated);
    }

    /// <summary>The ESCAPE character is part of the LIKE syntax: it stays a literal.</summary>
    protected internal override SqlExpression VisitLike(LikeExpression node)
    {
        var match = Visit(node.Match);
        var pattern = Visit(node.Pattern);
        return ReferenceEquals(match, node.Match) && ReferenceEquals(pattern, node.Pattern)
            ? node
            : new LikeExpression(match, pattern, node.EscapeChar, node.TypeMapping);
    }

    /// <summary>Whether the value of <paramref name="constant"/> is sent as a parameter.</summary>
    internal static bool ShouldParameterize(SqlConstantExpression constant)
    {
        if (constant is not { Value: { } value, TypeMapping: { } mapping } || constant.IsInline)
        {
            return false;
        }

        if (!CanCarryUserData(value) || IsInlineType(Nullable.GetUnderlyingType(mapping.ClrType) ?? mapping.ClrType))
        {
            return false;
        }

        var provider = mapping.ProviderClrType;
        return provider == typeof(string) || provider == typeof(byte[]) || provider == typeof(char)
               || provider == typeof(DateTime) || provider == typeof(DateTimeOffset) || provider == typeof(DateOnly)
               || provider == typeof(TimeOnly) || provider == typeof(TimeSpan) || provider == typeof(Guid) || provider == typeof(decimal);
    }

    /// <summary>Whether <paramref name="value"/>, a constant of a query, could be user data: anything but null, the empty string and the values of <see cref="IsInlineType"/>.</summary>
    internal static bool CanCarryUserData(object? value) => value is not (null or "") && !IsInlineType(value.GetType());

    /// <summary>Booleans, integers and floating-point numbers (and enums): values that come from code and are safe as literals.</summary>
    private static bool IsInlineType(Type type)
        => type.IsEnum || type == typeof(bool) || type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
           || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) || type == typeof(float) || type == typeof(double)
           || type == typeof(Half) || type == typeof(Int128) || type == typeof(UInt128) || type == typeof(nint) || type == typeof(nuint);

    /// <summary>
    /// Equal constants share a parameter. Stricter than <see cref="object.Equals(object)"/> where equal values still send
    /// different data (<see cref="ConstantValueEquality"/>, the same rules as the plan and shape cache keys): a
    /// <see cref="DateTime"/>'s Kind, a <see cref="DateTimeOffset"/>'s offset and a <see langword="decimal"/>'s scale.
    /// </summary>
    private readonly struct ConstantKey(object value, Type type, TypeMapping mapping) : IEquatable<ConstantKey>
    {
        public object Value { get; } = value;

        public Type Type { get; } = type;

        public TypeMapping Mapping { get; } = mapping;

        public bool Equals(ConstantKey other)
            => ReferenceEquals(Mapping, other.Mapping)
               && Type == other.Type
               && Value.GetType() == other.Value.GetType()
               && (Value is byte[] ? ReferenceEquals(Value, other.Value) : ConstantValueEquality.Equal(Value, other.Value));

        public override bool Equals(object? obj) => obj is ConstantKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Value is byte[] ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Value) : ConstantValueEquality.Hash(Value), Type, Mapping);
    }
}
