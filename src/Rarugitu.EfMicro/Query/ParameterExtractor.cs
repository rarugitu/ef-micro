using System.Linq.Expressions;
using System.Reflection;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// Step 1 of the pipeline (ARCHITECTURE.md §6, QRY-9): replaces every evaluatable subtree (closure fields, locals,
/// method calls that depend on neither query roots nor lambda parameters) with a <see cref="QueryParameterExpression"/>
/// and collects the values. Literal constants stay constants. Constants holding a <see cref="MicroContext"/> are rebound
/// to the executing context before evaluation (FLT-3). Captured queryables are inlined. Query roots lose their context
/// instance (cached expressions hold none); a root or captured query of another context instance is rejected (A-5).
/// </summary>
internal sealed class ParameterExtractor : ExpressionVisitor
{
    private readonly MicroContext _context;
    private readonly HashSet<Expression> _evaluatable;
    private readonly Dictionary<string, object?> _values;
    private readonly List<(Expression Node, Expression? Inlined)>? _sources;
    private readonly TagCount _tags;

    private ParameterExtractor(MicroContext context, HashSet<Expression> evaluatable, Dictionary<string, object?> values, List<(Expression Node, Expression? Inlined)>? sources, TagCount tags)
    {
        _context = context;
        _evaluatable = evaluatable;
        _values = values;
        _sources = sources;
        _tags = tags;
    }

    /// <summary>Extracts parameters from <paramref name="query"/>; returns the parameterized expression and the values.</summary>
    /// <param name="query">The query expression.</param>
    /// <param name="context">The executing context (FLT-3).</param>
    /// <param name="values">Receives the values, in extraction order.</param>
    /// <param name="sources">When given, receives the node each value was taken from, in the same order (see <see cref="QueryShapeCache"/>).</param>
    public static Expression Extract(Expression query, MicroContext context, Dictionary<string, object?> values, List<(Expression Node, Expression? Inlined)>? sources = null)
        => Extract(query, context, values, sources, new TagCount());

    private static Expression Extract(Expression query, MicroContext context, Dictionary<string, object?> values, List<(Expression Node, Expression? Inlined)>? sources, TagCount tags)
    {
        var nominator = new Nominator();
        nominator.Visit(query);
        var extractor = new ParameterExtractor(context, nominator.Evaluatable, values, sources, tags);
        return extractor.Visit(query)!;
    }

    /// <summary>
    /// The index in parameter names (<c>__name_N</c>): the number of values so far, not counting TagWith texts, so a tag
    /// does not rename the query's parameters.
    /// </summary>
    private int NextIndex => _values.Count - _tags.Value;

    public override Expression? Visit(Expression? node)
    {
        if (node is null)
        {
            return null;
        }

        if (_evaluatable.Contains(node) && ShouldParameterize(node))
        {
            // Literal-only subtrees (new[] { 1, 2 }, new DateTime(2026, 1, 1)) stay in the tree: they are part of the
            // query shape and become SQL constants (QRY-9).
            if (IsLiteral(node))
            {
                return node;
            }

            // Keep enum conversions, nullable lifting and char-to-number widening outside the parameter, so the parameter
            // has the enum (char) type and picks up the column's mapping (and value converter) during translation.
            if (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
                && IsTransparentConversion(convert))
            {
                return convert.Update(Visit(convert.Operand)!);
            }

            return Evaluate(node);
        }

        return base.Visit(node);
    }

    /// <summary>A query root of the executing context becomes the shared root without a context; another instance's throws.</summary>
    protected override Expression VisitExtension(Expression node)
    {
        if (node is EntityQueryRootExpression root)
        {
            CheckContext(root.Context, _context);
            return root.Unbound;
        }

        return base.VisitExtension(node);
    }

    /// <summary>
    /// Throws when a set or query of <paramref name="other"/> (<see langword="null"/>: none) is used in a query that
    /// <paramref name="executing"/> runs, like EF Core: its database, connection, transaction and filter values could be
    /// different, and the query would silently read them from the executing instance.
    /// </summary>
    internal static void CheckContext(MicroContext? other, MicroContext executing)
    {
        if (other is not null && !ReferenceEquals(other, executing))
        {
            throw new InvalidOperationException(
                "EF Micro: cannot use multiple context instances within a single query execution. The query combines a set or query of "
                + $"another '{other.GetType().Name}' instance with one of the executing instance (for example a set captured from another "
                + "context, or Concat/Join/Union with another context's set). Ensure the query uses a single context instance.");
        }
    }

    /// <summary>The constructor of a member-init expression must stay a <see cref="NewExpression"/>: only its arguments are visited.</summary>
    protected override Expression VisitMemberInit(MemberInitExpression node)
    {
        var newExpression = node.NewExpression.Update(Visit(node.NewExpression.Arguments));
        return node.Update(newExpression, Visit(node.Bindings, VisitMemberBinding));
    }

    /// <summary>The constructor of a list-init expression must stay a <see cref="NewExpression"/>: only its arguments are visited.</summary>
    protected override Expression VisitListInit(ListInitExpression node)
    {
        var newExpression = node.NewExpression.Update(Visit(node.NewExpression.Arguments));
        return node.Update(newExpression, Visit(node.Initializers, VisitElementInit));
    }

    /// <summary>
    /// <c>Skip(n)</c>/<c>Take(n)</c> always receive constants (Queryable wraps the int); they become parameters like in
    /// EF Core, so paging through results reuses one plan (QRY-10).
    /// </summary>
    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (node.Method.DeclaringType == typeof(Queryable)
            && node.Method.Name is nameof(Queryable.Skip) or nameof(Queryable.Take)
            && node.Arguments.Count == 2
            && node.Arguments[1] is ConstantExpression { Type: var type } count
            && type == typeof(int))
        {
            var source = Visit(node.Arguments[0])!;
            _sources?.Add((count, null));
            var name = $"__p_{NextIndex}";
            _values[name] = count.Value;
            return node.Update(null, [source, new QueryParameterExpression(name, typeof(int))]);
        }

        if (IsTagWith(node, out var tag))
        {
            // A-2: the text of TagWith is a value, so dynamic tags share one plan; it is never sent as a SQL parameter
            // (the plan renders it as a comment, QRY-12).
            var source = Visit(node.Arguments[0])!;
            _sources?.Add((tag, null));
            // '#' cannot occur in the other names (__name_N, where name is an identifier), so tags never collide with them.
            var name = $"__tag#{_tags.Value++}";
            _values[name] = tag.Value;
            return node.Update(null, [source, new QueryParameterExpression(name, typeof(string))]);
        }

        return base.VisitMethodCall(node);
    }

    /// <summary>A <c>TagWith(source, "text")</c> call, as the query operator builds it.</summary>
    internal static bool IsTagWith(MethodCallExpression node, out ConstantExpression tag)
    {
        if (node.Method.DeclaringType == typeof(MicroQueryableExtensions)
            && node.Method.Name == nameof(MicroQueryableExtensions.TagWith)
            && node.Arguments.Count == 2
            && node.Arguments[1] is ConstantExpression { Value: string } constant)
        {
            tag = constant;
            return true;
        }

        tag = null!;
        return false;
    }

    internal static bool IsTransparentConversion(UnaryExpression convert)
    {
        var from = Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type;
        var to = Nullable.GetUnderlyingType(convert.Type) ?? convert.Type;
        return convert.Method is null
               && (from.IsEnum || (from == to && convert.Operand.Type != convert.Type) || (from == typeof(char) && to != typeof(char) && to.IsPrimitive));
    }

    /// <summary>
    /// Spans (C# 14 binds <c>array.Contains(x)</c> to <c>MemoryExtensions.Contains(ReadOnlySpan&lt;T&gt;)</c>) cannot be
    /// boxed, so the span conversion stays in the tree and its operand becomes the parameter.
    /// </summary>
    internal static bool ShouldParameterize(Expression node)
        => node.NodeType is not (ExpressionType.Constant or ExpressionType.Lambda or ExpressionType.Quote or ExpressionType.Parameter)
           && node.Type != typeof(void)
           && !node.Type.IsByRefLike;

    /// <summary>Whether <paramref name="node"/> is built only from literals (no captured values, no method calls).</summary>
    internal static bool IsLiteral(Expression node)
        => node switch
        {
            ConstantExpression constant => constant.Value is not MicroContext,
            NewArrayExpression { NodeType: ExpressionType.NewArrayInit } array => array.Expressions.All(IsLiteral),
            NewExpression @new => @new.Arguments.All(IsLiteral) && @new.Arguments.Count > 0,
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } convert => IsLiteral(convert.Operand),
            _ => false,
        };

    private Expression Evaluate(Expression node)
    {
        var source = _sources?.Count ?? 0;
        _sources?.Add((node, null));
        var value = EvaluateValue(node, _context);

        if (value is IQueryable queryable && typeof(IQueryable).IsAssignableFrom(node.Type))
        {
            // A captured query (e.g. a MicroSet in a closure) is inlined, not sent as a parameter.
            CheckContext((queryable.Provider as MicroQueryProvider)?.Context, _context);
            _sources?[source] = (node, queryable.Expression);
            return Extract(queryable.Expression, _context, _values, _sources, _tags);
        }

        var name = $"__{ParameterName(node)}_{NextIndex}";
        _values[name] = value;
        return new QueryParameterExpression(name, node.Type);
    }

    /// <summary>Evaluates an evaluatable subtree for <paramref name="context"/>: closure chains directly, anything else compiled (interpreted).</summary>
    internal static object? EvaluateValue(Expression node, MicroContext context)
    {
        if (TryEvaluateFast(node, context, out var fast))
        {
            return fast;
        }

        var rebound = new ContextRebinder(context).Visit(node);
        var lambda = Expression.Lambda<Func<object?>>(Expression.Convert(rebound, typeof(object)));
        try
        {
            return lambda.Compile(preferInterpretation: true)();
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"EF Micro: an exception was thrown while evaluating the query parameter '{ExpressionPrinter.Print(node)}'. See the inner exception.", e);
        }
    }

    /// <summary>Fast path for closure field/property chains (the common case), without compiling.</summary>
    private static bool TryEvaluateFast(Expression node, MicroContext context, out object? value)
    {
        switch (node)
        {
            case ConstantExpression constant:
                value = constant.Value is MicroContext ? context : constant.Value;
                return true;

            case MemberExpression member:
                object? instance = null;
                if (member.Expression is not null && !TryEvaluateFast(member.Expression, context, out instance))
                {
                    value = null;
                    return false;
                }

                if (member.Expression is not null && instance is null)
                {
                    value = null;
                    return false;
                }

                switch (member.Member)
                {
                    case FieldInfo field:
                        value = field.GetValue(instance);
                        return true;
                    case PropertyInfo property:
                        value = property.GetValue(instance);
                        return true;
                }

                break;

            case UnaryExpression { NodeType: ExpressionType.Convert } convert
                when (Nullable.GetUnderlyingType(convert.Type) ?? convert.Type) == convert.Operand.Type || convert.Type == typeof(object):
                return TryEvaluateFast(convert.Operand, context, out value);
        }

        value = null;
        return false;
    }

    private static string ParameterName(Expression node)
    {
        while (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            node = unary.Operand;
        }

        if (node is MemberExpression { Member.Name: var name } && IsSimpleIdentifier(name))
        {
            return name;
        }

        return "p";
    }

    private static bool IsSimpleIdentifier(string name)
    {
        if (name.Length == 0 || !(char.IsAsciiLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '_')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Finds subtrees that can be evaluated on the client: no free lambda parameters and no query nodes.</summary>
    internal sealed class Nominator : ExpressionVisitor
    {
        private readonly Stack<HashSet<ParameterExpression>?> _frames = new();
        private bool _blocked;

        public HashSet<Expression> Evaluatable { get; } = new(ReferenceEqualityComparer.Instance);

        public override Expression? Visit(Expression? node)
        {
            if (node is null)
            {
                return null;
            }

            var parentBlocked = _blocked;
            _blocked = false;
            _frames.Push(null);

            base.Visit(node);

            var free = _frames.Pop();
            if (node is LambdaExpression lambda && free is not null)
            {
                foreach (var parameter in lambda.Parameters)
                {
                    free.Remove(parameter);
                }

                if (free.Count == 0)
                {
                    free = null;
                }
            }
            else if (node is ParameterExpression parameterNode)
            {
                free = [parameterNode];
            }

            var blocked = _blocked || IsBlocked(node);
            if (!blocked && free is null)
            {
                Evaluatable.Add(node);
            }

            if (free is not null && _frames.Count > 0)
            {
                var parent = _frames.Pop() ?? [];
                parent.UnionWith(free);
                _frames.Push(parent);
            }

            _blocked = parentBlocked || blocked;
            return node;
        }

        private static bool IsBlocked(Expression node)
            => node switch
            {
                EntityQueryRootExpression or QueryParameterExpression => true,
                { NodeType: ExpressionType.Extension } => true,

                // C# 14 binds array.Contains(x) to MemoryExtensions.Contains(ReadOnlySpan<T>, T) through an implicit
                // array-to-span conversion. Spans cannot be boxed or evaluated client-side: the conversion and every node
                // above it stay in the tree (the array operand becomes the parameter) and translation treats the call
                // like Enumerable.Contains.
                _ when node.Type.IsByRefLike => true,

                // Database functions, and Guid.NewGuid(), which runs per row on the server (QRY-4).
                MethodCallExpression call => call.Method.DeclaringType == typeof(MicroFunctions)
                                             || (call.Method.DeclaringType == typeof(Guid) && call.Method.Name == nameof(Guid.NewGuid)),
                _ => false,
            };
    }

    /// <summary>The number of TagWith texts extracted, shared with the extraction of inlined queries.</summary>
    private sealed class TagCount
    {
        public int Value;
    }

    /// <summary>Names a parameter after the member it reads (<c>__name_N</c>), like EF Core.</summary>
    internal static string NameFor(Expression node) => ParameterName(node);

    /// <summary>Replaces constants holding another context instance with the executing context (FLT-3).</summary>
    private sealed class ContextRebinder(MicroContext context) : ExpressionVisitor
    {
        protected override Expression VisitConstant(ConstantExpression node)
            => node.Value is MicroContext other && !ReferenceEquals(other, context) && node.Type.IsInstanceOfType(context)
                ? Expression.Constant(context, node.Type)
                : node;
    }
}
