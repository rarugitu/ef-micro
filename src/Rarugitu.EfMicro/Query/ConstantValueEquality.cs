namespace Rarugitu.EfMicro.Query;

/// <summary>
/// Equality of constant values wherever a constant identifies a plan or a SQL parameter: the plan cache key
/// (<see cref="ExpressionEqualityComparer"/>), the shape cache (<see cref="QueryShapeCache"/>) and the constants that share
/// a SQL parameter (S-5). Stricter than <see cref="object.Equals(object)"/> where equal values still send different data:
/// a <see cref="DateTime"/>'s Kind (PostgreSQL converts Local values to UTC and refuses Unspecified ones, D-23), a
/// <see cref="DateTimeOffset"/>'s offset and a <see langword="decimal"/>'s scale. The hash takes them into account too.
/// </summary>
internal static class ConstantValueEquality
{
    /// <summary>Whether two non-null constant values send the same data.</summary>
    public static bool Equal(object a, object b)
        => (a, b) switch
        {
            (DateTime x, DateTime y) => x.Ticks == y.Ticks && x.Kind == y.Kind,
            (DateTimeOffset x, DateTimeOffset y) => x.EqualsExact(y),
            (decimal x, decimal y) => x == y && x.Scale == y.Scale,
            _ => a.Equals(b),
        };

    /// <summary>The hash of a non-null constant value, consistent with <see cref="Equal"/>.</summary>
    public static int Hash(object value)
        => value switch
        {
            DateTime x => HashCode.Combine(x.Ticks, x.Kind),
            DateTimeOffset x => HashCode.Combine(x.Ticks, x.Offset),
            decimal x => HashCode.Combine(x, x.Scale),
            _ => value.GetHashCode(),
        };
}
