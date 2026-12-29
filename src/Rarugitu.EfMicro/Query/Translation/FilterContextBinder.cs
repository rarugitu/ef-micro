using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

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
/// A query captured by the filter (<c>var allowed = Memberships.Where(m =&gt; m.UserId == UserId).Select(m =&gt;
/// m.TenantId); ... o =&gt; allowed.Contains(o.TenantId)</c>) is inlined: its expression replaces the captured value
/// and is bound like the rest of the filter, so it is translated as a subquery with the executing context's values,
/// as a regular query inlines a captured queryable. Left as a value it would be run by the context that built the
/// model (S-1).
/// </para>
/// <para>
/// A filter can also reach the context in a way that cannot be rebound: a method, property getter or delegate of
/// another object that holds the context (<c>config.CurrentTenant()</c>, <c>tenantFunc()</c>, <c>holder.Tenant</c>
/// where the holder reaches the context through other objects), or a method call that returns a context. Such a
/// filter would read the first instance's values for every context instance, so it is reported as a model error
/// instead. A value passed to such code is searched for the context through every object reachable from its fields
/// (compiler-generated closures and delegate targets included), bounded by a visited set; arrays (and so the
/// contents of collections), strings, primitives, reflection objects and other context instances are not searched.
/// </para>
/// <para>
/// Any other value captured by the filter (<c>closure.tenant.Id</c>, <c>config._tenant.Id</c>) also stays the first
/// instance's, so it is a model error unless the filter passes it to <see cref="MicroFilter.Shared{T}"/>. Constants
/// written in the filter and static members are not captured.
/// </para>
/// </remarks>
internal sealed class FilterContextBinder : ExpressionVisitor
{
    /// <summary>
    /// The most objects searched for the context below one value passed to a method, getter or delegate: a guard against
    /// huge object graphs (a value reaching a whole service container), not a limit ordinary values come near.
    /// </summary>
    private const int MaxSearchedObjects = 100_000;

    private readonly MicroContext _context;
    private readonly HashSet<Expression> _evaluatable;
    private readonly HashSet<object> _inlining = new(ReferenceEqualityComparer.Instance);
    private readonly List<Expression> _shared = [];
    private Expression? _unbindable;
    private Expression? _captured;
    private string? _hint;
    private bool _inChain;
    private bool _inShared;

    private FilterContextBinder(MicroContext context, HashSet<Expression> evaluatable)
    {
        _context = context;
        _evaluatable = evaluatable;
    }

    /// <summary>
    /// Returns <paramref name="filter"/> with captured queries inlined and every reference to <paramref name="context"/>
    /// made a constant; sets <paramref name="unbindable"/> to the first sub-expression that reaches the context in a way
    /// that cannot be rebound, and <paramref name="hint"/> to advice specific to it, if any. <paramref name="captured"/> is the
    /// first captured value that the filter does not read through the context, and <paramref name="shared"/> has those that it
    /// allows with <see cref="MicroFilter.Shared{T}"/>.
    /// </summary>
    public static LambdaExpression Bind(
        LambdaExpression filter,
        MicroContext context,
        out Expression? unbindable,
        out string? hint,
        out Expression? captured,
        out IReadOnlyList<Expression> shared)
    {
        var nominator = new ParameterExtractor.Nominator();
        nominator.Visit(filter.Body);
        var binder = new FilterContextBinder(context, nominator.Evaluatable);
        var body = binder.Visit(filter.Body)!;
        unbindable = binder._unbindable;
        hint = binder._hint;
        captured = binder._captured;
        shared = binder._shared;
        return body == filter.Body ? filter : Expression.Lambda(filter.Type, body, filter.Parameters);
    }

    public override Expression? Visit(Expression? node)
    {
        if (node is null)
        {
            return null;
        }

        if (TryInlineQuery(node) is { } inlined)
        {
            return inlined;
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

        if (node is MethodCallExpression { Method: { Name: nameof(MicroFilter.Shared) } method, Arguments: [var operand] } && method.DeclaringType == typeof(MicroFilter))
        {
            var (outer, captured) = (_inShared, _captured);
            (_inShared, _captured) = (true, null);
            var allowed = Visit(operand)!;
            if (_captured is not null)
            {
                _shared.Add(operand);
            }

            (_inShared, _captured) = (outer, captured);
            return allowed;
        }

        // Only the whole chain says what it reads: closure.holder.Db.TenantId is read through the context.
        var isPart = _inChain;
        _inChain = IsAccessChain(node);
        var visited = base.Visit(node)!;
        _inChain = isPart;
        if (!isPart && _captured is null && IsCaptured(visited))
        {
            _captured = visited;
        }
        else if (visited is MethodCallExpression { Object: ConstantExpression target } && ReferenceEquals(target, _captured))
        {
            _captured = visited; // the configuration class's method says more than the class itself
        }

        CheckOpaqueOperands(visited);
        return visited;
    }

    /// <summary>
    /// Whether <paramref name="node"/> reads an object the filter captured (a closure, a configuration class) that is not the
    /// context. The compiler captures only in such objects: other constants are written in the filter.
    /// </summary>
    private bool IsCaptured(Expression node)
        => IsAccessChain(node) && Root(node) is { Value: { } root } && !ReferenceEquals(root, _context) && root is not ValueType && !IsLeaf(root);

    /// <summary>A captured value as the filter's source names it: <c>tenant.Id</c>, not <c>value(…+&lt;&gt;c__DisplayClass0_0).tenant.Id</c>.</summary>
    public static string Describe(Expression node)
    {
        return Name(node) ?? ExpressionPrinter.Print(node, 200, hideValues: true);

        static string? Name(Expression? node)
            => node switch
            {
                ConstantExpression { Value: { } value } when !IsLeaf(value) && value is not System.Collections.IEnumerable => "this",
                MemberExpression { Expression: null } member => $"{member.Member.DeclaringType!.Name}.{member.Member.Name}",
                MemberExpression member when Name(member.Expression) is { } instance => Join(instance, member.Member.Name),
                MethodCallExpression { Object: { } target, Arguments.Count: 0 } call when Name(target) is { } instance => Join(instance, call.Method.Name) + "()",
                InvocationExpression { Arguments.Count: 0 } invocation when Name(invocation.Expression) is { } function => function + "()",
                UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } unary => Name(unary.Operand),
                _ => null,
            };

        // The compiler names the field of a primary constructor's parameter <tenant>P.
        static string Join(string instance, string member)
        {
            member = member.StartsWith('<') && member.IndexOf('>', StringComparison.Ordinal) is > 1 and var end ? member[1..end] : member;
            return instance == "this" ? member : $"{instance}.{member}";
        }
    }

    /// <summary>The constant an access chain starts at; <see langword="null"/> for a static member.</summary>
    private static ConstantExpression? Root(Expression? node)
        => node switch
        {
            ConstantExpression constant => constant,
            MemberExpression member => Root(member.Expression),
            UnaryExpression unary => Root(unary.Operand),
            _ => null,
        };

    /// <summary>
    /// A captured EF Micro query (a field or property chain holding an <see cref="IQueryable"/>, e.g. a closure's
    /// <c>allowed</c> or the context's <c>Memberships</c>) or the context's <c>Set&lt;T&gt;()</c>, replaced by its
    /// expression, bound in turn; otherwise <see langword="null"/>. Queries of other providers are left to the query pipeline.
    /// </summary>
    private Expression? TryInlineQuery(Expression node)
    {
        if (!typeof(IQueryable).IsAssignableFrom(node.Type)
            || !(IsSetOfContext(node, out var value) || (IsAccessChain(node) && TryEvaluate(node, out value)))
            || value is not IQueryable { Provider: MicroQueryProvider } query
            || !_inlining.Add(query))
        {
            return null;
        }

        try
        {
            var nominator = new ParameterExtractor.Nominator();
            nominator.Visit(query.Expression);
            _evaluatable.UnionWith(nominator.Evaluatable);
            return Visit(query.Expression);
        }
        finally
        {
            _inlining.Remove(query);
        }
    }

    /// <summary>Whether <paramref name="node"/> calls <see cref="MicroContext.Set{TEntity}"/> on the context that builds the model.</summary>
    private bool IsSetOfContext(Expression node, out object? set)
    {
        set = null;
        if (node is not MethodCallExpression { Object: { } target } call
            || call.Method.DeclaringType != typeof(MicroContext)
            || call.Method.Name != nameof(MicroContext.Set)
            || !IsAccessChain(target)
            || !TryEvaluate(target, out var context)
            || !ReferenceEquals(context, _context))
        {
            return false;
        }

        set = call.Method.Invoke(_context, null);
        return true;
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

        if (References(value))
        {
            _unbindable = consumer;
            if (value is IQueryable)
            {
                _hint = $"'{ExpressionPrinter.Print(operand, 100, hideValues: true)}' is a query of the context that built the model used as a sequence, so that context would run it: "
                        + "declare it as IQueryable<T> (not IEnumerable<T>) so it is inlined into the filter as a subquery.";
            }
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
    private bool StartsAtContext(Expression node) => ReferenceEquals(Root(node)?.Value, _context);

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
    /// Whether the context is reachable from <paramref name="value"/>: the value itself, a delegate's target, or any
    /// object reachable through instance fields (closures, user objects, queries and their providers), searched breadth
    /// first with a visited set, so deep and cyclic object graphs are handled (S-1).
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "A best-effort safety check at model build: fields removed by trimming are fields no code reads, so they cannot leak the context.")]
    private bool References(object? value)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Queue<object>();
        Enqueue(value);
        while (pending.Count > 0 && visited.Count <= MaxSearchedObjects)
        {
            var current = pending.Dequeue();
            if (ReferenceEquals(current, _context))
            {
                return true;
            }

            if (current is Delegate @delegate)
            {
                foreach (var single in @delegate.GetInvocationList())
                {
                    Enqueue(single.Target);
                }

                continue;
            }

            for (var type = current.GetType(); type is not null && type != typeof(object); type = type.BaseType)
            {
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (field.FieldType.IsPointer || field.FieldType.IsByRefLike || field.FieldType.IsPrimitive || field.FieldType.IsEnum || field.FieldType == typeof(string))
                    {
                        continue;
                    }

                    try
                    {
                        Enqueue(field.GetValue(current));
                    }
                    catch (Exception e) when (e is ArgumentException or MemberAccessException or NotSupportedException or InvalidOperationException)
                    {
                    }
                }
            }
        }

        return false;

        void Enqueue(object? item)
        {
            if (item is not null && (ReferenceEquals(item, _context) || (!IsLeaf(item) && visited.Add(item))))
            {
                pending.Enqueue(item);
            }
        }
    }

    /// <summary>
    /// Values not searched: they cannot hold the context, or their contents are not the user's (other contexts,
    /// reflection), or they are arrays (collections are not searched element by element).
    /// </summary>
    private static bool IsLeaf(object value)
    {
        var type = value.GetType();
        return type.IsPrimitive
               || type.IsEnum
               || type.IsArray
               || type.IsPointer
               || value is string or decimal or DateTime or DateTimeOffset or TimeSpan or Guid or DateOnly or TimeOnly
               || value is MicroContext or MemberInfo or Module or Assembly or Pointer;
    }
}
