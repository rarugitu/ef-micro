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
internal sealed class QueryPipeline : IQueryPipeline
{
    private readonly ContextServices services;

    // Both plan caches are bounded (PlanCache.MaxEntries); the shape cache short-circuits parameter extraction on hits.
    private readonly PlanCache<QueryPlan> _cache = new();
    private readonly QueryShapeCache _shapes = new();
    private readonly Func<Expression, QueryPlan> _compile;
    private readonly PlanCache<WritePlan> _writeCache = new();
    private readonly ConcurrentDictionary<(Metadata.IEntityType EntityType, string Alias), Update.WriteFilter?> _writeFilters = new();

    public QueryPipeline(ContextServices services)
    {
        this.services = services;
        _compile = Compile;
    }

    /// <summary>Number of plans compiled so far (used by tests to verify plan caching, QRY-10).</summary>
    public int CompiledPlanCount => _cache.CompiledCount;

    /// <summary>Number of query shapes cached in front of the plan cache (used by tests).</summary>
    internal int CachedShapeCount => _shapes.Count;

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
        var builder = new StringBuilder();
        for (var i = 0; i < plan.Statements.Length; i++)
        {
            if (i > 0)
            {
                builder.Append("\n\n");
            }

            AppendStatement(builder, plan.Statements[i].GetSql(queryContext.ParameterValues), queryContext);
        }

        return builder.ToString();
    }

    private void AppendStatement(StringBuilder builder, GeneratedSql sql, QueryContext queryContext)
    {
        var generator = services.Provider.CreateQuerySqlGenerator();
        var start = builder.Length;

        // Declare parameters in extraction order (the order they appear in the LINQ query), like EF Core.
        var order = queryContext.ParameterValues.Keys.Select((name, index) => (name, index)).ToDictionary(x => x.name, x => x.index);
        foreach (var parameter in sql.Parameters.OrderBy(p => order.GetValueOrDefault(sql.CollectionParameters?.GetValueOrDefault(p.Name)?.CollectionName ?? p.Name, int.MaxValue)))
        {
            var value = queryContext.ParameterValues.GetValueOrDefault(parameter.Name);
            var declared = parameter;
            if (sql.CollectionParameters?.GetValueOrDefault(parameter.Name) is { } source)
            {
                var items = (queryContext.ParameterValues.GetValueOrDefault(source.CollectionName) as System.Collections.IEnumerable)?.Cast<object?>().Where(v => v is not null).ToList() ?? [];
                value = source.Kind switch
                {
                    CollectionParameterKind.Element => items.Count > 0 ? items[source.ValueIndex(items.Count)] : null,
                    CollectionParameterKind.Json => StatementPlan.ToJson(items, source.ElementMapping),
                    _ => items,
                };
                declared = source.Kind == CollectionParameterKind.Element ? parameter.WithTypeMapping(source.ElementMapping) : parameter;
            }

            builder.Append(generator.GenerateParameterDeclaration(declared, value)).Append('\n');
        }

        if (builder.Length > start)
        {
            builder.Append('\n');
        }

        builder.Append(sql.CommandText);
    }

    public Task<int> ExecuteDeleteAsync(MicroContext context, Expression query, CancellationToken cancellationToken)
        => ExecuteWriteAsync(context, new ExecuteDeleteExpression(query), cancellationToken);

    public Task<int> ExecuteUpdateAsync(MicroContext context, Expression query, IReadOnlyList<UpdateSetter> setters, CancellationToken cancellationToken)
        => ExecuteWriteAsync(context, new ExecuteUpdateExpression(query, setters), cancellationToken);

    /// <summary>Renders the SQL of an ExecuteDelete (<paramref name="setters"/> null) or ExecuteUpdate, with parameter declarations.</summary>
    internal string ToWriteQueryString(MicroContext context, Expression query, IReadOnlyList<UpdateSetter>? setters)
    {
        Expression command = setters is null ? new ExecuteDeleteExpression(query) : new ExecuteUpdateExpression(query, setters);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var parameterized = ParameterExtractor.Extract(command, context, values);
        var plan = _writeCache.GetOrAdd(parameterized, CompileWrite);
        var queryContext = new QueryContext(context, ParameterValues.From(values, plan.RuntimeParameters.Length));
        ComputeRuntimeParameters(plan.RuntimeParameters, queryContext);
        var builder = new StringBuilder();
        AppendStatement(builder, plan.GetSql(queryContext.ParameterValues), queryContext);
        return builder.ToString();
    }

    private async Task<int> ExecuteWriteAsync(MicroContext context, Expression command, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var parameterized = ParameterExtractor.Extract(command, context, values);
        var plan = _writeCache.GetOrAdd(parameterized, CompileWrite);
        var queryContext = new QueryContext(context, ParameterValues.From(values, plan.RuntimeParameters.Length));
        ComputeRuntimeParameters(plan.RuntimeParameters, queryContext);
        return await QueryExecutor.ExecuteNonQueryAsync(plan, queryContext, cancellationToken).ConfigureAwait(false);
    }

    private WritePlan CompileWrite(Expression command)
    {
        var compilationContext = new QueryCompilationContext(services);
        var preprocessed = new QueryPreprocessor(compilationContext).Process(command);
        var translator = new QueryTranslator(compilationContext);
        var sqlCommand = translator.TranslateWrite(preprocessed, out var entityType);
        compilationContext.ValidateIgnoredQueryFilters();
        sqlCommand = (SqlCommandExpression)new TypeMappingFinalizer(services.Provider.SqlExpressionFactory).Visit(sqlCommand)!;
        sqlCommand = WritePlan.PostProcess(sqlCommand, services.Provider);
        sqlCommand = (SqlCommandExpression)new ConstantParameterizer(compilationContext).Visit(sqlCommand);
        return new WritePlan(sqlCommand, services.Provider, compilationContext.RuntimeParameters.Values.ToArray(), entityType);
    }

    /// <summary>
    /// FLT-5: translates the entity type's filters that apply to writes into a predicate over a single table with the
    /// given alias (an empty alias renders unqualified columns). Captured context members become parameters whose values
    /// <see cref="Update.WriteFilter.AddParameterValues"/> computes from the executing context. Returns <see langword="null"/> when
    /// no write filter is active. Cached per entity type and alias.
    /// </summary>
    public Update.WriteFilter? TranslateWriteFilters(Metadata.IEntityType entityType, string tableAlias)
        => _writeFilters.GetOrAdd((entityType, tableAlias), key => QueryWriteFilter.Create(services, key.EntityType, key.Alias));

    internal static void ComputeRuntimeParameters(RuntimeParameter[] parameters, QueryContext queryContext)
    {
        if (parameters.Length == 0)
        {
            return;
        }

        var values = queryContext.ParameterValues;
        foreach (var parameter in parameters)
        {
            values.Set(parameter.Name, parameter.Compute(queryContext.Context, values));
        }
    }

    private (QueryPlan Plan, QueryContext QueryContext) Prepare(MicroContext context, Expression query)
    {
        var analysis = QueryShapeCache.Analyze(query);
        try
        {
            if (analysis is { } shape && _shapes.Find(query, shape) is { } entry && TryEvaluate(entry, shape.Slots, context) is { } cached)
            {
                var hit = new QueryContext(context, cached);
                ComputeRuntimeParameters(entry.Plan.RuntimeParameters, hit);
                return (entry.Plan, hit);
            }

            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            var sources = analysis is null ? null : new List<(Expression, Expression?)>();
            var parameterized = ParameterExtractor.Extract(query, context, values, sources);
            var plan = _cache.GetOrAdd(parameterized, _compile);
            if (analysis is { } added)
            {
                _shapes.TryAdd(query, added, sources!, values.Keys, values.Count, plan);
            }

            var queryContext = new QueryContext(context, ParameterValues.From(values, plan.RuntimeParameters.Length));
            ComputeRuntimeParameters(plan.RuntimeParameters, queryContext);
            return (plan, queryContext);
        }
        finally
        {
            analysis?.Release();
        }
    }

    /// <summary>
    /// The parameter values of a cached shape, evaluated from its slots as the extractor would; <see langword="null"/>
    /// when a captured query no longer has the cached root, which changes the shape (the regular path runs then).
    /// </summary>
    private static ParameterValues? TryEvaluate(QueryShapeCache.Entry entry, List<Expression> slots, MicroContext context)
    {
        var values = new object?[entry.Names.Length];
        var next = 0;
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            var value = ParameterExtractor.EvaluateValue(slot, context);
            var inlines = value is IQueryable && typeof(IQueryable).IsAssignableFrom(slot.Type);
            if (entry.Kinds[i] == QueryShapeCache.SlotKind.InlinedRoot)
            {
                if (!inlines || !entry.Inlined[i]!.Equals(((IQueryable)value!).Expression))
                {
                    return null;
                }

                continue;
            }

            if (inlines)
            {
                return null;
            }

            values[next++] = value;
        }

        return new ParameterValues(entry.Names, values, entry.ValueCount);
    }

    private QueryPlan Compile(Expression query)
    {
        var compilationContext = new QueryCompilationContext(services);
        var preprocessed = new QueryPreprocessor(compilationContext).Process(query);
        var translator = new QueryTranslator(compilationContext);
        var shaped = translator.Translate(preprocessed);
        var plan = new PlanCompiler(translator).Compile(shaped);

        // After the plan: Include joins (built by the plan compiler) apply filters too.
        compilationContext.ValidateIgnoredQueryFilters();
        return plan;
    }
}

/// <summary>
/// Caches compiled query and write plans by the structural shape of the parameterized expression (QRY-10). Bounded:
/// past 10,000 shapes (queries built from unbounded inputs, e.g. dynamic expression trees) plans are compiled per
/// execution instead of growing memory without limit.
/// </summary>
internal sealed class PlanCache<TPlan>
    where TPlan : class
{
    internal const int MaxEntries = 10_000;
    private readonly ConcurrentDictionary<Expression, TPlan> _plans = new(ExpressionEqualityComparer.Instance);
    private int _compiled;

    public int CompiledCount => _compiled;

    public int Count => _plans.Count;

    public TPlan GetOrAdd(Expression query, Func<Expression, TPlan> compile)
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
