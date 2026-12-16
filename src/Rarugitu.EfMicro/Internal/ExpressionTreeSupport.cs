using System.Diagnostics.CodeAnalysis;

namespace Rarugitu.EfMicro.Internal;

/// <summary>
/// Keeps what LINQ expression trees built by the C# compiler need at run time under NativeAOT.
/// </summary>
/// <remarks>
/// <para>
/// For <see cref="decimal"/> operands the C# compiler emits <c>Expression.GreaterThan(left, right)</c> (and Add, Equal, ...)
/// <em>without</em> the operator method, because it treats decimal as a built-in type. <c>System.Linq.Expressions</c> then
/// looks up <c>decimal.op_GreaterThan</c> by reflection. NativeAOT does not generate reflection metadata for those operators
/// unless something asks for it, so the lookup fails and building the lambda throws
/// <c>InvalidOperationException: The binary operator GreaterThan is not defined for the types 'System.Decimal' and 'System.Decimal'</c>
/// in user code, before EF Micro sees the query. Every other type (int, DateTime, Guid, string, enums, user-defined
/// operators) passes the method handle or needs no lookup, so it is unaffected.
/// </para>
/// <para>
/// <see cref="MicroSet{TEntity}"/>'s constructor depends on <see cref="PreserveDecimalOperators"/>, so any app that queries
/// through EF Micro keeps exactly these operator methods reflectable (about 20 KB of metadata) and needs no rd.xml.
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
    internal static void PreserveDecimalOperators()
    {
    }
}
