using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Turns the values a global query filter captures into runtime parameters (FLT-3). A filter written in
/// <c>OnModelCreating</c> as <c>e =&gt; e.TenantId == TenantId</c> captures the context that built the model; each
/// captured subtree becomes a parameter computed from the <em>executing</em> context, so one cached plan serves every
/// context instance with that instance's values. Filters that reach the building context another way (a configuration
/// class's constructor parameter, a static helper's parameter, a local copy of <c>this</c>) were rewritten by
/// <see cref="FilterContextBinder"/> at model build so that they too hold it as a constant, and captured EF Micro
/// queries were inlined there, so they are translated as subqueries rather than becoming parameter values.
/// </summary>
internal sealed class FilterParameterizer : ExpressionVisitor
{
    private readonly HashSet<Expression> _evaluatable;
    private readonly QueryCompilationContext _context;
    private readonly Func<int> _nextIndex;
    private readonly Expression _filter;

    private FilterParameterizer(Expression filter, HashSet<Expression> evaluatable, QueryCompilationContext context, Func<int> nextIndex)
    {
        _filter = filter;
        _evaluatable = evaluatable;
        _context = context;
        _nextIndex = nextIndex;
    }

    public static LambdaExpression Parameterize(LambdaExpression filter, QueryCompilationContext context, Func<int> nextIndex)
    {
        var nominator = new ParameterExtractor.Nominator();
        nominator.Visit(filter.Body);
        var body = new FilterParameterizer(filter.Body, nominator.Evaluatable, context, nextIndex).Visit(filter.Body)!;
        return Expression.Lambda(filter.Type, body, filter.Parameters);
    }

    public override Expression? Visit(Expression? node)
    {
        if (node is null || !_evaluatable.Contains(node) || !ParameterExtractor.ShouldParameterize(node))
        {
            return base.Visit(node);
        }

        // As in a query: a (nullable) enum stays an enum, so the value goes through the column's converter.
        if (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
            && ParameterExtractor.IsTransparentConversion(convert))
        {
            return convert.Update(Visit(convert.Operand)!);
        }

        var name = $"__ef_filter_{ParameterExtractor.NameFor(node)}_{_nextIndex()}";
        var compute = Compile(node);
        _context.RuntimeParameters.TryAdd(name, new RuntimeParameter(name, (executing, _) => Evaluate(compute, node, executing)));
        return new QueryParameterExpression(name, node.Type);
    }

    /// <summary>A value C# would not evaluate (<c>TenantId == null || e.TenantId == TenantId.Value</c>) is null when computing it throws.</summary>
    private object? Evaluate(Func<MicroContext, object?> compute, Expression node, MicroContext executing)
    {
        try
        {
            return compute(executing);
        }
        catch (Exception) when (ParameterExtractor.IsSkipped(_filter, node, executing))
        {
            return null;
        }
    }

    /// <summary>Compiles the captured subtree with every context constant replaced by the executing context.</summary>
    private static Func<MicroContext, object?> Compile(Expression node)
    {
        var context = Expression.Parameter(typeof(MicroContext), "context");
        var body = new ContextReplacer(context).Visit(node)!;
        return Expression.Lambda<Func<MicroContext, object?>>(Expression.Convert(body, typeof(object)), context)
            .Compile(preferInterpretation: !RuntimeFeature.IsDynamicCodeCompiled);
    }

    private sealed class ContextReplacer(ParameterExpression context) : ExpressionVisitor
    {
        protected override Expression VisitConstant(ConstantExpression node)
            => node.Value is MicroContext ? Expression.Convert(context, node.Type) : node;
    }
}
