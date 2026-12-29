using System.Linq.Expressions;
using System.Reflection;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// Step 1 of the pipeline (ARCHITECTURE.md §6, QRY-9): replaces every evaluatable subtree (closure fields, locals,
/// method calls that depend on neither query roots nor lambda parameters) with a <see cref="QueryParameterExpression"/>
/// and collects the values. Literal constants stay constants, except lists, whose contents can change
/// while the plan is cached. A captured context keeps its own values: only query filters
/// are rebound to the executing context (FLT-3, <see cref="Translation.FilterParameterizer"/>). Captured queryables are inlined. Query roots lose their context
/// instance (cached expressions hold none); a root or captured query of another context instance is rejected (A-5).
/// </summary>
internal sealed class ParameterExtractor : ExpressionVisitor
{
    private readonly MicroContext _context;
    private readonly HashSet<Expression> _evaluatable;
    private readonly Dictionary<string, object?> _values;
    private readonly List<(Expression Node, Expression? Inlined)>? _sources;
    private readonly SharedState _shared;
    private readonly Expression _query;

    private ParameterExtractor(Expression query, MicroContext context, HashSet<Expression> evaluatable, Dictionary<string, object?> values, List<(Expression Node, Expression? Inlined)>? sources, SharedState shared)
    {
        _query = query;
        _context = context;
        _evaluatable = evaluatable;
        _values = values;
        _sources = sources;
        _shared = shared;
    }

    /// <summary>Extracts parameters from <paramref name="query"/>; returns the parameterized expression and the values.</summary>
    /// <param name="query">The query expression.</param>
    /// <param name="context">The executing context.</param>
    /// <param name="values">Receives the values, in extraction order.</param>
    /// <param name="sources">When given, receives the node each value was taken from, in the same order (see <see cref="QueryShapeCache"/>).</param>
    public static Expression Extract(Expression query, MicroContext context, Dictionary<string, object?> values, List<(Expression Node, Expression? Inlined)>? sources = null)
        => Extract(query, context, values, sources, new SharedState());

    private static Expression Extract(Expression query, MicroContext context, Dictionary<string, object?> values, List<(Expression Node, Expression? Inlined)>? sources, SharedState shared)
    {
        var nominator = new Nominator();
        nominator.Visit(query);
        var extractor = new ParameterExtractor(query, context, nominator.Evaluatable, values, sources, shared);
        return extractor.Visit(query)!;
    }

    /// <summary>
    /// The index in parameter names (<c>__name_N</c>): the number of values so far, not counting TagWith texts, so a tag
    /// does not rename the query's parameters.
    /// </summary>
    private int NextIndex => _values.Count - _shared.Tags;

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

    /// <summary>
    /// A list in the tree (<c>Expression.Constant(list)</c>, <c>list.AsQueryable()</c>) is a value: as a part of the plan, its
    /// values at that time would be used for good.
    /// </summary>
    protected override Expression VisitConstant(ConstantExpression node) => IsList(node.Value) ? Evaluate(node) : node;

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

        if (node.Method.DeclaringType == typeof(MicroQueryableExtensions) && node.Method.Name == nameof(MicroQueryableExtensions.IgnoreQueryFilters))
        {
            // The filter names are part of the query's shape.
            return node.Update(null, [Visit(node.Arguments[0])!, .. node.Arguments.Skip(1)]);
        }

        if (IsContainsEntity(node, out var item))
        {
            // Queryable.Contains wraps the element in a constant: an entity is a value of the execution, its key can change.
            var source = Visit(node.Arguments[0])!;
            _sources?.Add((item, null));
            var name = $"__p_{NextIndex}";
            _values[name] = item.Value;
            return node.Update(null, [source, new QueryParameterExpression(name, item.Type)]);
        }

        if (IsTagWith(node, out var tag))
        {
            // A-2: the text of TagWith is a value, so dynamic tags share one plan; it is never sent as a SQL parameter
            // (the plan renders it as a comment, QRY-12).
            var source = Visit(node.Arguments[0])!;
            _sources?.Add((tag, null));
            // '#' cannot occur in the other names (__name_N, where name is an identifier), so tags never collide with them.
            var name = $"__tag#{_shared.Tags++}";
            _values[name] = tag.Value;
            return node.Update(null, [source, new QueryParameterExpression(name, typeof(string))]);
        }

        if (node.Method.DeclaringType == typeof(MicroQueryableExtensions)
            && node.Method.Name is nameof(MicroQueryableExtensions.Include) or nameof(MicroQueryableExtensions.ThenInclude)
            && node.Arguments.Count == 2
            && node.Arguments[1] is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression { Body: MethodCallExpression } filtered } quote)
        {
            return node.Update(null, [Visit(node.Arguments[0])!, VisitFilteredInclude(quote, filtered)]);
        }

        return base.VisitMethodCall(node);
    }

    /// <summary>
    /// The lambda of a filtered Include. One that is repeated (to add another <c>ThenInclude</c>) uses the parameters of the
    /// first, so the translator sees that both are the same filter (REL-6).
    /// </summary>
    private Expression VisitFilteredInclude(UnaryExpression quote, LambdaExpression lambda)
    {
        foreach (var (known, reused) in _shared.FilteredIncludes ??= [])
        {
            if (ExpressionEqualityComparer.Instance.Equals(known, lambda))
            {
                return reused;
            }
        }

        var extracted = Visit(quote)!;
        _shared.FilteredIncludes.Add((lambda, extracted));
        return extracted;
    }

    /// <summary>A <c>query.Contains(entity)</c> call, as <see cref="Queryable"/> builds it.</summary>
    internal static bool IsContainsEntity(MethodCallExpression node, out ConstantExpression item)
    {
        item = null!;
        if (node.Method.DeclaringType != typeof(Queryable) || node.Method.Name != nameof(Queryable.Contains) || node.Arguments.Count != 2
            || node.Arguments[1] is not ConstantExpression { Value: not (null or string or System.Collections.IEnumerable) } constant || constant.Type.IsValueType)
        {
            return false;
        }

        item = constant;
        return true;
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
               && ((to == typeof(object) && convert.Operand.Type.IsValueType) || from.IsEnum || (from == to && convert.Operand.Type != convert.Type) || (from == typeof(char) && to != typeof(char) && to.IsPrimitive));
    }

    /// <summary>
    /// Spans (C# 14 binds <c>array.Contains(x)</c> to <c>MemoryExtensions.Contains(ReadOnlySpan&lt;T&gt;)</c>) cannot be
    /// boxed, so the span conversion stays in the tree and its operand becomes the parameter.
    /// </summary>
    internal static bool ShouldParameterize(Expression node)
        => node.NodeType is not (ExpressionType.Constant or ExpressionType.Lambda or ExpressionType.Quote or ExpressionType.Parameter)
           && node.Type != typeof(void)
           && !node.Type.IsByRefLike;

    /// <summary>Whether <paramref name="value"/> is a list or other sequence of values in memory.</summary>
    private static bool IsList(object? value) => value is System.Collections.IEnumerable and not (string or byte[]) && !IsQuery(value);

    /// <summary>Whether <paramref name="value"/> is a query to inline (not a queryable over a list, <see cref="EnumerableQuery"/>).</summary>
    internal static bool IsQuery(object? value) => value is IQueryable and not EnumerableQuery;

    /// <summary>Whether <paramref name="node"/> is built only from literals (no captured values, no method calls).</summary>
    internal static bool IsLiteral(Expression node)
        => node switch
        {
            ConstantExpression constant => constant.Value is not MicroContext && !IsList(constant.Value),
            NewArrayExpression { NodeType: ExpressionType.NewArrayInit } array => array.Expressions.All(IsLiteral),
            NewExpression @new => @new.Arguments.All(IsLiteral) && @new.Arguments.Count > 0,
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } convert => IsLiteral(convert.Operand),
            _ => false,
        };

    /// <summary>
    /// An operator that runs a query (<c>db.Orders.First(...)</c>, <c>db.Orders.Max(...)</c>) inside another query. It is
    /// translated as a subquery. Evaluating it as a captured value would run a query of its own, without the navigations
    /// the rest of the expression reads. Operators over <c>AsQueryable()</c> of a local collection are still evaluated.
    /// </summary>
    internal static bool IsTerminalQueryOperator(MethodCallExpression call)
    {
        if (call.Method.DeclaringType != typeof(Queryable) || call.Arguments.Count == 0 || typeof(IQueryable).IsAssignableFrom(call.Type))
        {
            return false;
        }

        var source = call.Arguments[0];
        while (source is MethodCallExpression { Method.DeclaringType: var type, Arguments: { Count: > 0 } arguments } inner && type == typeof(Queryable))
        {
            if (inner.Method.Name == nameof(Queryable.AsQueryable))
            {
                return false;
            }

            source = arguments[0];
        }

        return true;
    }

    private Expression Evaluate(Expression node)
    {
        var source = _sources?.Count ?? 0;
        _sources?.Add((node, null));
        var value = EvaluateValue(node, _query);

        if (IsQuery(value) && value is IQueryable queryable && typeof(IQueryable).IsAssignableFrom(node.Type))
        {
            // A captured query (e.g. a MicroSet in a closure) is inlined, not sent as a parameter.
            CheckContext((queryable.Provider as MicroQueryProvider)?.Context, _context);
            _sources?[source] = (node, queryable.Expression);
            return Extract(queryable.Expression, _context, _values, _sources, _shared);
        }

        if (value is LambdaExpression lambda && typeof(Expression).IsAssignableFrom(node.Type))
        {
            // A captured predicate or selector (c.Orders.AsQueryable().Where(isRecent)) is part of the query, not a value.
            _sources?[source] = (node, lambda);
            return Expression.Quote(Extract(lambda, _context, _values, _sources, _shared));
        }

        var name = $"__{ParameterName(node)}_{NextIndex}";
        _values[name] = value;
        return new QueryParameterExpression(name, node.Type);
    }

    /// <summary>
    /// Evaluates a parameter of <paramref name="query"/>. When that throws and C# would not have evaluated the node
    /// (<c>date == null || o.Date == date.Value</c> with a null <c>date</c>), the value is null: the SQL has the same
    /// condition, so the parameter has no effect.
    /// </summary>
    internal static object? EvaluateValue(Expression node, Expression query)
    {
        try
        {
            return ComputeValue(node, null);
        }
        catch (Exception) when (IsSkipped(query, node, null))
        {
            return null;
        }
    }

    /// <summary>Whether C#'s short-circuit operators skip <paramref name="node"/> in <paramref name="query"/> for the captured values.</summary>
    /// <param name="query">The query, or the body of a query filter.</param>
    /// <param name="node">The node whose evaluation threw.</param>
    /// <param name="rebindTo">For a query filter: the executing context, whose values replace those of the captured one (FLT-3).</param>
    internal static bool IsSkipped(Expression query, Expression node, MicroContext? rebindTo) => ShortCircuit.Skips(query, node, rebindTo);

    /// <summary>
    /// Evaluates an evaluatable subtree: closure chains directly, anything else compiled (interpreted). A captured context
    /// is read as captured, unless <paramref name="rebindTo"/> takes its place (query filters only: in a query, another
    /// instance's <c>TenantId</c> is the value the code asked for).
    /// </summary>
    private static object? ComputeValue(Expression node, MicroContext? rebindTo)
    {
        if (TryEvaluateFast(node, rebindTo, out var fast))
        {
            return fast;
        }

        var rebound = rebindTo is null ? node : new ContextRebinder(rebindTo).Visit(node);
        var lambda = Expression.Lambda<Func<object?>>(Expression.Convert(rebound, typeof(object)));
        try
        {
            return lambda.Compile(preferInterpretation: true)();
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"EF Micro: an exception was thrown while evaluating the query parameter '{Translation.TranslationErrors.Print(node)}'. See the inner exception.", e);
        }
    }

    /// <summary>Fast path for closure field/property chains (the common case), without compiling.</summary>
    private static bool TryEvaluateFast(Expression node, MicroContext? rebindTo, out object? value)
    {
        switch (node)
        {
            case ConstantExpression constant:
                value = rebindTo is not null && constant.Value is MicroContext ? rebindTo : constant.Value;
                return true;

            case MemberExpression member:
                object? instance = null;
                if (member.Expression is not null && !TryEvaluateFast(member.Expression, rebindTo, out instance))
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
                return TryEvaluateFast(convert.Operand, rebindTo, out value);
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
                                             || (call.Method.DeclaringType == typeof(Guid) && call.Method.Name == nameof(Guid.NewGuid))
                                             || IsTerminalQueryOperator(call),
                _ => false,
            };
    }

    /// <summary>Finds out whether C#'s short-circuit operators skip a node. Runs only after evaluating the node threw.</summary>
    private sealed class ShortCircuit : ExpressionVisitor
    {
        private readonly Expression _target;
        private readonly MicroContext? _rebindTo;
        private readonly HashSet<Expression> _evaluatable;
        private bool _skipped;
        private bool _result;

        private ShortCircuit(Expression target, MicroContext? rebindTo, HashSet<Expression> evaluatable)
        {
            _target = target;
            _rebindTo = rebindTo;
            _evaluatable = evaluatable;
        }

        public static bool Skips(Expression query, Expression target, MicroContext? rebindTo)
        {
            var nominator = new Nominator();
            nominator.Visit(query);
            var finder = new ShortCircuit(target, rebindTo, nominator.Evaluatable);
            finder.Visit(query);
            return finder._result;
        }

        public override Expression? Visit(Expression? node)
        {
            if (ReferenceEquals(node, _target))
            {
                _result |= _skipped;
                return node;
            }

            return base.Visit(node);
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            Visit(node.Left);
            var skipsRight = node.NodeType switch
            {
                ExpressionType.OrElse => TryEvaluate(node.Left, out var left) && left is true,
                ExpressionType.AndAlso => TryEvaluate(node.Left, out var left) && left is false,
                ExpressionType.Coalesce => TryEvaluate(node.Left, out var left) && left is not null,
                _ => false,
            };
            VisitBranch(node.Right, skipsRight);
            return node;
        }

        protected override Expression VisitConditional(ConditionalExpression node)
        {
            Visit(node.Test);
            var known = TryEvaluate(node.Test, out var test);
            VisitBranch(node.IfTrue, known && test is false);
            VisitBranch(node.IfFalse, known && test is true);
            return node;
        }

        private void VisitBranch(Expression node, bool skipped)
        {
            var outer = _skipped;
            _skipped |= skipped;
            Visit(node);
            _skipped = outer;
        }

        private bool TryEvaluate(Expression node, out object? value)
        {
            value = null;
            if (!_evaluatable.Contains(node))
            {
                // A condition that reads rows can still be known: false when one side of && is, true when one side of || is.
                if (node is BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.OrElse } binary)
                {
                    var decisive = binary.NodeType == ExpressionType.OrElse;
                    if ((TryEvaluate(binary.Left, out var left) && left is bool l && l == decisive)
                        || (TryEvaluate(binary.Right, out var right) && right is bool r && r == decisive))
                    {
                        value = decisive;
                        return true;
                    }
                }

                return false;
            }

            try
            {
                value = ComputeValue(node, _rebindTo);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>What the extraction of a query shares with that of the queries inlined into it.</summary>
    private sealed class SharedState
    {
        /// <summary>The number of TagWith texts extracted.</summary>
        public int Tags;

        /// <summary>The lambdas of filtered Includes, before and after their extraction.</summary>
        public List<(LambdaExpression Lambda, Expression Extracted)>? FilteredIncludes;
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
