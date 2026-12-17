using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Rewrites a query filter once, when the model is built, so that every sub-expression that evaluates to the context
/// instance building the model becomes a constant holding that instance (FLT-3). <see cref="FilterParameterizer"/>
/// replaces those constants with the executing context, so each context instance reads its own values.
/// </summary>
/// <remarks>
/// <para>
/// A filter written in <c>OnModelCreating</c> as <c>e =&gt; e.TenantId == TenantId</c> captures <c>this</c> directly. A
/// filter written in a configuration class (<c>new OrderConfig(this)</c>), a static helper (<c>Filters.Apply(model,
/// this)</c>) or after copying <c>this</c> to a local reaches the same instance through member access on a closure or
/// configuration object (<c>closure.db</c>, <c>config.db</c>). Every such access chain (constants, fields, properties,
/// reference conversions) whose value is the building context is replaced, whatever its static type, like EF Core
/// replaces every expression of the context type.
/// </para>
/// <para>
/// A filter can also reach the context in a way that cannot be rebound: a method, property getter or delegate of
/// another object that holds the context (<c>config.CurrentTenant()</c>, <c>tenantFunc()</c>), or a method call that
/// returns a context. Such a filter would read the first instance's values for every context instance, so it is
/// reported as a model error instead. Objects are inspected for a reference to the context through their own fields,
/// the fields of objects those fields hold, and through compiler-generated closures and delegate targets.
/// </para>
/// </remarks>
internal sealed class FilterContextBinder : ExpressionVisitor
{
    /// <summary>How many levels of user objects are inspected below a value passed to a method, getter or delegate.</summary>
    private const int ReferenceScanDepth = 1;

    private readonly MicroContext _context;
    private readonly HashSet<Expression> _evaluatable;
    private Expression? _unbindable;

    private FilterContextBinder(MicroContext context, HashSet<Expression> evaluatable)
    {
        _context = context;
        _evaluatable = evaluatable;
    }

    /// <summary>
    /// Returns <paramref name="filter"/> with every reference to <paramref name="context"/> made a constant; sets
    /// <paramref name="unbindable"/> to the first sub-expression that reaches the context in a way that cannot be rebound.
    /// </summary>
    public static LambdaExpression Bind(LambdaExpression filter, MicroContext context, out Expression? unbindable)
    {
        var nominator = new ParameterExtractor.Nominator();
        nominator.Visit(filter.Body);
        var binder = new FilterContextBinder(context, nominator.Evaluatable);
        var body = binder.Visit(filter.Body)!;
        unbindable = binder._unbindable;
        return body == filter.Body ? filter : Expression.Lambda(filter.Type, body, filter.Parameters);
    }

    public override Expression? Visit(Expression? node)
    {
        if (node is null)
        {
            return null;
        }

        if (!node.Type.IsValueType && node.Type.IsInstanceOfType(_context))
        {
            if (IsAccessChain(node))
            {
                if (node is ConstantExpression constant && ReferenceEquals(constant.Value, _context))
                {
                    return node;
                }

                if (TryEvaluate(node, out var value) && ReferenceEquals(value, _context))
                {
                    return Expression.Constant(_context, node.Type);
                }
            }
            else if (typeof(MicroContext).IsAssignableFrom(node.Type) && _evaluatable.Contains(node))
            {
                // A method call (or any other computed node) that produces a context: its result cannot be redirected.
                _unbindable ??= node;
                return node;
            }
        }

        var visited = base.Visit(node)!;
        CheckOpaqueOperands(visited);
        return visited;
    }

    /// <summary>
    /// Values passed to code EF Micro cannot see into (a method, a property getter, a delegate, a constructor, an
    /// operator) must not hold the context: that code would keep reading the first instance. Field access is transparent
    /// and handled by <see cref="Visit"/>; values whose access chain starts at the context are rebound.
    /// </summary>
    private void CheckOpaqueOperands(Expression node)
    {
        switch (node)
        {
            case MethodCallExpression call:
                Check(node, call.Object);
                foreach (var argument in call.Arguments)
                {
                    Check(node, argument);
                }

                break;

            case MemberExpression { Member: PropertyInfo } member:
                Check(node, member.Expression);
                break;

            case InvocationExpression invocation:
                Check(node, invocation.Expression);
                foreach (var argument in invocation.Arguments)
                {
                    Check(node, argument);
                }

                break;

            case NewExpression @new:
                foreach (var argument in @new.Arguments)
                {
                    Check(node, argument);
                }

                break;

            case IndexExpression index:
                Check(node, index.Object);
                foreach (var argument in index.Arguments)
                {
                    Check(node, argument);
                }

                break;

            case BinaryExpression { Method: not null } binary:
                Check(node, binary.Left);
                Check(node, binary.Right);
                break;

            case UnaryExpression { Method: not null } unary:
                Check(node, unary.Operand);
                break;
        }
    }

    private void Check(Expression consumer, Expression? operand)
    {
        if (_unbindable is not null
            || operand is null
            || !IsAccessChain(operand)
            || StartsAtContext(operand)
            || !TryEvaluate(operand, out var value))
        {
            return;
        }

        if (References(value, ReferenceScanDepth, new HashSet<object>(ReferenceEqualityComparer.Instance)))
        {
            _unbindable = consumer;
        }
    }

    /// <summary>Constants, static members and member access, field or property, on them, with reference conversions.</summary>
    private static bool IsAccessChain(Expression node)
        => node switch
        {
            ConstantExpression => true,
            MemberExpression member => member.Expression is null || IsAccessChain(member.Expression),
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs, Method: null } unary
                => !unary.Type.IsValueType && !unary.Operand.Type.IsValueType && IsAccessChain(unary.Operand),
            _ => false,
        };

    /// <summary>Whether the chain starts at a constant holding the context (after rewriting), so it is rebound as a whole.</summary>
    private bool StartsAtContext(Expression node)
        => node switch
        {
            ConstantExpression constant => ReferenceEquals(constant.Value, _context),
            MemberExpression { Expression: { } instance } => StartsAtContext(instance),
            UnaryExpression unary => StartsAtContext(unary.Operand),
            _ => false,
        };

    /// <summary>Evaluates an access chain; <see langword="false"/> when it cannot be evaluated (a getter threw, a null instance).</summary>
    private static bool TryEvaluate(Expression node, out object? value)
    {
        value = null;
        try
        {
            switch (node)
            {
                case ConstantExpression constant:
                    value = constant.Value;
                    return true;

                case MemberExpression member:
                    object? instance = null;
                    if (member.Expression is not null && (!TryEvaluate(member.Expression, out instance) || instance is null))
                    {
                        return false;
                    }

                    switch (member.Member)
                    {
                        case FieldInfo field:
                            value = field.GetValue(instance);
                            return true;
                        case PropertyInfo { GetMethod: not null } property when property.GetIndexParameters().Length == 0:
                            value = property.GetValue(instance);
                            return true;
                        default:
                            return false;
                    }

                case UnaryExpression unary:
                    if (!TryEvaluate(unary.Operand, out var operand))
                    {
                        return false;
                    }

                    value = operand is null || unary.Type.IsInstanceOfType(operand) ? operand : null;
                    return value is not null || operand is null || unary.NodeType == ExpressionType.TypeAs;

                default:
                    return false;
            }
        }
        catch (Exception e) when (e is TargetInvocationException or ArgumentException or MemberAccessException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether <paramref name="value"/> is the context or holds it: as a delegate target, through compiler-generated
    /// closures (any depth) or through the fields of user objects (<paramref name="depth"/> more levels).
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "A best-effort safety check at model build: fields removed by trimming are fields no code reads, so they cannot leak the context.")]
    private bool References(object? value, int depth, HashSet<object> visited)
    {
        if (value is null)
        {
            return false;
        }

        if (ReferenceEquals(value, _context))
        {
            return true;
        }

        if (depth < 0 || IsLeaf(value) || !visited.Add(value))
        {
            return false;
        }

        if (value is Delegate @delegate)
        {
            foreach (var single in @delegate.GetInvocationList())
            {
                if (References(single.Target, depth, visited))
                {
                    return true;
                }
            }

            return false;
        }

        var closure = value.GetType().IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);
        for (var type = value.GetType(); type is not null && type != typeof(object); type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (field.FieldType.IsPointer || field.FieldType.IsByRefLike)
                {
                    continue;
                }

                object? fieldValue;
                try
                {
                    fieldValue = field.GetValue(value);
                }
                catch (Exception e) when (e is ArgumentException or MemberAccessException or NotSupportedException)
                {
                    continue;
                }

                if (References(fieldValue, closure || fieldValue is Delegate ? depth : depth - 1, visited))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Values that cannot hold the context, or whose internals are not the user's (other contexts, queries, reflection).</summary>
    private static bool IsLeaf(object value)
    {
        var type = value.GetType();
        return type.IsPrimitive
               || type.IsEnum
               || type.IsArray
               || type.IsPointer
               || value is string or decimal or DateTime or DateTimeOffset or TimeSpan or Guid or DateOnly or TimeOnly
               || value is MicroContext or IQueryable or MemberInfo or Module or Assembly;
    }
}
