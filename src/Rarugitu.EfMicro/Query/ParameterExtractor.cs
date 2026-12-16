using System.Linq.Expressions;
using System.Reflection;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// Step 1 of the pipeline (ARCHITECTURE.md §6, QRY-9): replaces every evaluatable subtree (closure fields, locals,
/// method calls that depend on neither query roots nor lambda parameters) with a <see cref="QueryParameterExpression"/>
/// and collects the values. Literal constants stay constants. Constants holding a <see cref="MicroContext"/> are rebound
/// to the executing context before evaluation (FLT-3). Captured queryables are inlined.
/// </summary>
internal sealed class ParameterExtractor : ExpressionVisitor
{
    private readonly MicroContext _context;
    private readonly HashSet<Expression> _evaluatable;
    private readonly Dictionary<string, object?> _values;

    private ParameterExtractor(MicroContext context, HashSet<Expression> evaluatable, Dictionary<string, object?> values)
    {
        _context = context;
        _evaluatable = evaluatable;
        _values = values;
    }

    /// <summary>Extracts parameters from <paramref name="query"/>; returns the parameterized expression and the values.</summary>
    public static Expression Extract(Expression query, MicroContext context, Dictionary<string, object?> values)
    {
        var nominator = new Nominator();
        nominator.Visit(query);
        var extractor = new ParameterExtractor(context, nominator.Evaluatable, values);
        return extractor.Visit(query)!;
    }

    public override Expression? Visit(Expression? node)
    {
        if (node is null)
        {
            return null;
        }

        if (_evaluatable.Contains(node) && ShouldParameterize(node))
        {
            // Keep enum conversions and nullable lifting outside the parameter, so the parameter has the enum type and
            // picks up the column's mapping (and value converter) during translation.
            if (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
                && IsTransparentConversion(convert))
            {
                return convert.Update(Visit(convert.Operand)!);
            }

            return Evaluate(node);
        }

        return base.Visit(node);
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
            var name = $"__p_{_values.Count}";
            _values[name] = count.Value;
            return node.Update(null, [source, new QueryParameterExpression(name, typeof(int))]);
        }

        return base.VisitMethodCall(node);
    }

    private static bool IsTransparentConversion(UnaryExpression convert)
    {
        var from = Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type;
        var to = Nullable.GetUnderlyingType(convert.Type) ?? convert.Type;
        return convert.Method is null && (from.IsEnum || (from == to && convert.Operand.Type != convert.Type));
    }

    private static bool ShouldParameterize(Expression node)
        => node.NodeType is not (ExpressionType.Constant or ExpressionType.Lambda or ExpressionType.Quote or ExpressionType.Parameter)
           && node.Type != typeof(void);

    private Expression Evaluate(Expression node)
    {
        var value = EvaluateValue(node);

        if (value is IQueryable queryable && typeof(IQueryable).IsAssignableFrom(node.Type))
        {
            // A captured query (e.g. a MicroSet in a closure) is inlined, not sent as a parameter.
            return Extract(queryable.Expression, _context, _values);
        }

        var name = $"__{ParameterName(node)}_{_values.Count}";
        _values[name] = value;
        return new QueryParameterExpression(name, node.Type);
    }

    private object? EvaluateValue(Expression node)
    {
        if (TryEvaluateFast(node, out var fast))
        {
            return fast;
        }

        var rebound = new ContextRebinder(_context).Visit(node);
        var lambda = Expression.Lambda<Func<object?>>(Expression.Convert(rebound, typeof(object)));
        try
        {
            return lambda.Compile(preferInterpretation: true)();
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"EF Micro: an exception was thrown while evaluating the query parameter '{node}'. See the inner exception.", e);
        }
    }

    /// <summary>Fast path for closure field/property chains (the common case), without compiling.</summary>
    private bool TryEvaluateFast(Expression node, out object? value)
    {
        switch (node)
        {
            case ConstantExpression constant:
                value = constant.Value is MicroContext ? _context : constant.Value;
                return true;

            case MemberExpression member:
                object? instance = null;
                if (member.Expression is not null && !TryEvaluateFast(member.Expression, out instance))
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
                    case PropertyInfo property when property.GetIndexParameters().Length == 0:
                        value = property.GetValue(instance);
                        return true;
                }

                break;

            case UnaryExpression { NodeType: ExpressionType.Convert } convert
                when (Nullable.GetUnderlyingType(convert.Type) ?? convert.Type) == convert.Operand.Type || convert.Type == typeof(object):
                return TryEvaluateFast(convert.Operand, out value);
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
    private sealed class Nominator : ExpressionVisitor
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
                MethodCallExpression call => call.Method.DeclaringType == typeof(MicroFunctions),
                _ => false,
            };
    }

    /// <summary>Replaces constants holding another context instance with the executing context (FLT-3).</summary>
    private sealed class ContextRebinder(MicroContext context) : ExpressionVisitor
    {
        protected override Expression VisitConstant(ConstantExpression node)
            => node.Value is MicroContext other && !ReferenceEquals(other, context) && node.Type.IsInstanceOfType(context)
                ? Expression.Constant(context, node.Type)
                : node;
    }
}
