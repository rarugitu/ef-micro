using System.Diagnostics.CodeAnalysis;

namespace Rarugitu.EfMicro.Internal;

/// <summary>
/// Keeps the operator methods that LINQ expression trees look up by reflection reflectable under NativeAOT.
/// </summary>
/// <remarks>
/// <para>
/// <c>Expression.Equal(left, right)</c>, <c>Expression.GreaterThan(left, right)</c> and the arithmetic factories, when called
/// without a <c>MethodInfo</c>, handle primitive numeric types, enums, <see cref="bool"/> and reference equality natively. For
/// any other operand type they look up the user-defined operator (<c>op_Equality</c>, <c>op_GreaterThan</c>, ...) by
/// reflection. NativeAOT generates reflection metadata only for methods something asks for, so the lookup fails and the
/// factory throws <c>InvalidOperationException: The binary operator GreaterThan is not defined for the types
/// 'System.Decimal' and 'System.Decimal'</c>.
/// </para>
/// <para>
/// Two callers hit this. First, the C# compiler: it emits the operator's method handle for every type except
/// <see cref="decimal"/>, which it treats as built-in, so <c>p =&gt; p.Price &gt; 10m</c> fails in user code before EF Micro sees
/// the query. Second, EF Micro itself, which builds predicates at run time, for example <c>FindAsync</c> on a
/// <see cref="Guid"/> key.
/// </para>
/// <para>
/// <see cref="MicroSet{TEntity}"/>'s constructor depends on <see cref="PreserveOperators"/>, so every app that queries through
/// EF Micro keeps exactly these operators reflectable: decimal arithmetic and comparisons, and the comparisons of the other
/// non-primitive types EF Micro maps (MAP-9). The source generator does the same for user-defined operators on struct
/// member types, such as strongly typed ids. No rd.xml is needed.
/// </para>
/// </remarks>
internal static class ExpressionTreeSupport
{
    [DynamicDependency("op_Addition", typeof(decimal))]
    [DynamicDependency("op_Subtraction", typeof(decimal))]
    [DynamicDependency("op_Multiply", typeof(decimal))]
    [DynamicDependency("op_Division", typeof(decimal))]
    [DynamicDependency("op_Modulus", typeof(decimal))]
    [DynamicDependency("op_UnaryNegation", typeof(decimal))]
    [DynamicDependency("op_UnaryPlus", typeof(decimal))]
    [DynamicDependency("op_Increment", typeof(decimal))]
    [DynamicDependency("op_Decrement", typeof(decimal))]
    [DynamicDependency("op_Equality", typeof(decimal))]
    [DynamicDependency("op_Inequality", typeof(decimal))]
    [DynamicDependency("op_LessThan", typeof(decimal))]
    [DynamicDependency("op_LessThanOrEqual", typeof(decimal))]
    [DynamicDependency("op_GreaterThan", typeof(decimal))]
    [DynamicDependency("op_GreaterThanOrEqual", typeof(decimal))]
    [DynamicDependency("op_Equality", typeof(Guid))]
    [DynamicDependency("op_Inequality", typeof(Guid))]
    [DynamicDependency("op_LessThan", typeof(Guid))]
    [DynamicDependency("op_LessThanOrEqual", typeof(Guid))]
    [DynamicDependency("op_GreaterThan", typeof(Guid))]
    [DynamicDependency("op_GreaterThanOrEqual", typeof(Guid))]
    [DynamicDependency("op_Equality", typeof(DateTime))]
    [DynamicDependency("op_Inequality", typeof(DateTime))]
    [DynamicDependency("op_LessThan", typeof(DateTime))]
    [DynamicDependency("op_LessThanOrEqual", typeof(DateTime))]
    [DynamicDependency("op_GreaterThan", typeof(DateTime))]
    [DynamicDependency("op_GreaterThanOrEqual", typeof(DateTime))]
    [DynamicDependency("op_Equality", typeof(DateTimeOffset))]
    [DynamicDependency("op_Inequality", typeof(DateTimeOffset))]
    [DynamicDependency("op_LessThan", typeof(DateTimeOffset))]
    [DynamicDependency("op_LessThanOrEqual", typeof(DateTimeOffset))]
    [DynamicDependency("op_GreaterThan", typeof(DateTimeOffset))]
    [DynamicDependency("op_GreaterThanOrEqual", typeof(DateTimeOffset))]
    [DynamicDependency("op_Equality", typeof(DateOnly))]
    [DynamicDependency("op_Inequality", typeof(DateOnly))]
    [DynamicDependency("op_LessThan", typeof(DateOnly))]
    [DynamicDependency("op_LessThanOrEqual", typeof(DateOnly))]
    [DynamicDependency("op_GreaterThan", typeof(DateOnly))]
    [DynamicDependency("op_GreaterThanOrEqual", typeof(DateOnly))]
    [DynamicDependency("op_Equality", typeof(TimeOnly))]
    [DynamicDependency("op_Inequality", typeof(TimeOnly))]
    [DynamicDependency("op_LessThan", typeof(TimeOnly))]
    [DynamicDependency("op_LessThanOrEqual", typeof(TimeOnly))]
    [DynamicDependency("op_GreaterThan", typeof(TimeOnly))]
    [DynamicDependency("op_GreaterThanOrEqual", typeof(TimeOnly))]
    [DynamicDependency("op_Equality", typeof(TimeSpan))]
    [DynamicDependency("op_Inequality", typeof(TimeSpan))]
    [DynamicDependency("op_LessThan", typeof(TimeSpan))]
    [DynamicDependency("op_LessThanOrEqual", typeof(TimeSpan))]
    [DynamicDependency("op_GreaterThan", typeof(TimeSpan))]
    [DynamicDependency("op_GreaterThanOrEqual", typeof(TimeSpan))]
    internal static void PreserveOperators()
    {
    }
}
