using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Text;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Query.Execution;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Query.Translation;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// The runtime query pipeline (ARCHITECTURE.md §6): parameter extraction → plan cache → preprocessing → translation →
/// provider post-processing and SQL generation → execution. One instance per <see cref="ContextServices"/>.
/// </summary>
internal sealed class QueryPipeline(ContextServices services) : IQueryPipeline
{
    private readonly QueryPlanCache _cache = new();
    private readonly ConcurrentDictionary<Metadata.IEntityType, EntityMaterializer> _materializers = new();

    /// <summary>Number of plans compiled so far (used by tests to verify plan caching, QRY-10).</summary>
    public int CompiledPlanCount => _cache.CompiledCount;

    public IEnumerable<TResult> Enumerate<TResult>(MicroContext context, Expression query)
    {
        var (plan, queryContext) = Prepare(context, query);
        return QueryExecutor.Enumerate<TResult>(plan, queryContext);
    }

    public IAsyncEnumerable<TResult> EnumerateAsync<TResult>(MicroContext context, Expression query, CancellationToken cancellationToken = default)
    {
        var (plan, queryContext) = Prepare(context, query);
        return QueryExecutor.EnumerateAsync<TResult>(plan, queryContext, cancellationToken);
    }

    public TResult Execute<TResult>(MicroContext context, Expression query)
    {
        var (plan, queryContext) = Prepare(context, query);
        return QueryExecutor.ExecuteSingle<TResult>(plan, queryContext);
    }

    public Task<TResult> ExecuteAsync<TResult>(MicroContext context, Expression query, CancellationToken cancellationToken)
    {
        var (plan, queryContext) = Prepare(context, query);
        return QueryExecutor.ExecuteSingleAsync<TResult>(plan, queryContext, cancellationToken);
    }

    public string ToQueryString(MicroContext context, Expression query)
    {
        var (plan, queryContext) = Prepare(context, query);
        var generator = services.Provider.CreateQuerySqlGenerator();
        var builder = new StringBuilder();
        // Declare parameters in extraction order (the order they appear in the LINQ query), like EF Core.
        var order = queryContext.ParameterValues.Keys.Select((name, index) => (name, index)).ToDictionary(x => x.name, x => x.index);
        foreach (var parameter in plan.Sql.Parameters.OrderBy(p => order.GetValueOrDefault(p.Name, int.MaxValue)))
        {
            builder.Append(generator.GenerateParameterDeclaration(parameter, queryContext.ParameterValues.GetValueOrDefault(parameter.Name))).Append('\n');
        }

        if (builder.Length > 0)
        {
            builder.Append('\n');
        }

        return builder.Append(plan.Sql.CommandText).ToString();
    }

    public Task<int> ExecuteDeleteAsync(MicroContext context, Expression query, CancellationToken cancellationToken)
        => throw TranslationErrors.NotImplemented("ExecuteDeleteAsync", "WRT-5");

    public Task<int> ExecuteUpdateAsync(MicroContext context, Expression query, IReadOnlyList<UpdateSetter> setters, CancellationToken cancellationToken)
        => throw TranslationErrors.NotImplemented("ExecuteUpdateAsync", "WRT-5");

    internal EntityMaterializer GetMaterializer(Metadata.IEntityType entityType)
        => _materializers.GetOrAdd(entityType, static e => new EntityMaterializer(e));

    private (QueryPlan Plan, QueryContext QueryContext) Prepare(MicroContext context, Expression query)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var parameterized = ParameterExtractor.Extract(query, context, values);
        var plan = _cache.GetOrAdd(parameterized, Compile);
        return (plan, new QueryContext(context, values));
    }

    private QueryPlan Compile(Expression query)
    {
        var compilationContext = new QueryCompilationContext(services);
        var preprocessed = new QueryPreprocessor(compilationContext).Process(query);
        var shaped = new QueryableMethodTranslator(compilationContext).Translate(preprocessed);

        var provider = services.Provider;
        var select = (SelectExpression)provider.PostProcess(shaped.Select);
        var generator = provider.CreateQuerySqlGenerator();
        var sql = generator.Generate(select);

        QueryShaper shaper = shaped.Projection switch
        {
            EntityProjection entity => new EntityShaper(GetMaterializer(entity.EntityType), 0),
            ScalarProjection => new ScalarShaper(select.Projections[0].Expression.TypeMapping!, 0),
            _ => throw new InvalidOperationException("EF Micro: unknown projection kind."),
        };

        return new QueryPlan(select, sql, generator.ParameterPrefix, shaper, shaped.Cardinality, shaped.ElementType);
    }
}

/// <summary>Caches compiled plans by the structural shape of the parameterized expression (QRY-10).</summary>
internal sealed class QueryPlanCache
{
    private const int MaxEntries = 10_000;
    private readonly ConcurrentDictionary<Expression, QueryPlan> _plans = new(ExpressionEqualityComparer.Instance);
    private int _compiled;

    public int CompiledCount => _compiled;

    public QueryPlan GetOrAdd(Expression query, Func<Expression, QueryPlan> compile)
    {
        if (_plans.TryGetValue(query, out var plan))
        {
            return plan;
        }

        plan = compile(query);
        Interlocked.Increment(ref _compiled);
        if (_plans.Count < MaxEntries)
        {
            _plans.TryAdd(query, plan);
        }

        return plan;
    }
}
