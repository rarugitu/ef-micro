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

    // The caches are bounded (A-2: PlanCache.MaxEntries, least recently used entries evicted); the shape cache
    // short-circuits parameter extraction on hits.
    private PlanCache<QueryPlan> _cache = null!;
    private QueryShapeCache _shapes = null!;

    // Whether queries use the shape cache. A shape can only hit for an expression whose parameterized tree is in the plan
    // cache, so the pipeline starts using it when the plan cache first returns a plan it compiled before (a query runs
    // again). Until then queries don't analyze their shapes, and the first queries of a process don't JIT-compile the
    // analysis (cold start, PRD §9). Set once; a thread that still reads false takes the regular path.
    private bool _useShapes;
    private readonly Func<Expression, QueryPlan> _compile;
    private PlanCache<WritePlan> _writeCache = null!;
    // Created on first use: only writes to entity types with filters need it (and a dictionary keyed by a tuple is
    // JIT-compiled, PRD §9).
    private ConcurrentDictionary<(Metadata.IEntityType EntityType, string Alias), Update.WriteFilter?>? _writeFilters;

    public QueryPipeline(ContextServices services)
    {
        this.services = services;
        _compile = Compile;
        CreateCaches(PlanCache<QueryPlan>.MaxEntries, useShapes: false);
    }

    /// <summary>
    /// Replaces the caches with empty ones holding at most <paramref name="capacity"/> entries each, the shape cache in use
    /// from the next query on (tests only).
    /// </summary>
    internal void CreateCaches(int capacity) => CreateCaches(capacity, useShapes: true);

    /// <summary>Uses the shape cache from the next query on, before any query runs again (tests only).</summary>
    internal void UseShapeCache() => _useShapes = true;

    private void CreateCaches(int capacity, bool useShapes)
    {
        var context = services.ContextName;
        var dbSystem = Diagnostics.MicroTelemetry.DbSystemName(services.Provider.Name);
        _cache = new PlanCache<QueryPlan>(new QueryCacheInfo("query_plan", "query plan", context, dbSystem), capacity);
        _shapes = new QueryShapeCache(new QueryCacheInfo("query_shape", "query shape", context, dbSystem), capacity);
        _writeCache = new PlanCache<WritePlan>(new QueryCacheInfo("write_plan", "ExecuteUpdate/ExecuteDelete plan", context, dbSystem), capacity);
        Diagnostics.MicroTelemetry.RegisterCache(_cache);
        Diagnostics.MicroTelemetry.RegisterCache(_shapes);
        Diagnostics.MicroTelemetry.RegisterCache(_writeCache);
        _useShapes = useShapes;
    }

    /// <summary>Number of plans compiled so far (used by tests to verify plan caching, QRY-10).</summary>
    public int CompiledPlanCount => _cache.CompiledCount;

    /// <summary>Number of query shapes cached in front of the plan cache (used by tests).</summary>
    internal int CachedShapeCount => _shapes.Count;

    /// <summary>Number of query plans cached (used by tests).</summary>
    internal int CachedPlanCount => _cache.Count;

    /// <summary>Number of ExecuteUpdate/ExecuteDelete plans cached (used by tests).</summary>
    internal int CachedWritePlanCount => _writeCache.Count;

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
        var (plan, queryContext) = PrepareWrite(context, command);
        var builder = new StringBuilder();
        AppendStatement(builder, plan.GetSql(queryContext.ParameterValues), queryContext);
        return builder.ToString();
    }

    private async Task<int> ExecuteWriteAsync(MicroContext context, Expression command, CancellationToken cancellationToken)
    {
        var (plan, queryContext) = PrepareWrite(context, command);
        return await QueryExecutor.ExecuteNonQueryAsync(plan, queryContext, cancellationToken).ConfigureAwait(false);
    }

    private (WritePlan Plan, QueryContext QueryContext) PrepareWrite(MicroContext context, Expression command)
    {
        using var errors = TranslationErrors.ShowValues(context.Options.IsSensitiveDataLoggingEnabled);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var parameterized = ParameterExtractor.Extract(command, context, values);
        var plan = _writeCache.GetOrAdd(parameterized, CompileWrite, context.Options.Logger);
        var queryContext = new QueryContext(context, ParameterValues.From(values, plan.RuntimeParameters.Length));
        CompleteValues(plan.RuntimeParameters, plan.CollectionParameters, queryContext);
        return (plan, queryContext);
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
        return new WritePlan(sqlCommand, services.Provider, compilationContext.RuntimeParameters.Values.ToArray(), entityType)
        {
            Tags = TagPrefix.Create(compilationContext.TagParameters),
        };
    }

    /// <summary>
    /// FLT-5: translates the entity type's filters that apply to writes into a predicate over a single table with the
    /// given alias (or its own name, when the command gives it no alias). Captured context members become parameters whose values
    /// <see cref="Update.WriteFilter.AddParameterValues"/> computes from the executing context. Returns <see langword="null"/> when
    /// no write filter is active. Cached per entity type and alias.
    /// </summary>
    public Update.WriteFilter? TranslateWriteFilters(Metadata.IEntityType entityType, string tableAlias)
        => (_writeFilters ?? Interlocked.CompareExchange(ref _writeFilters, new(), null) ?? _writeFilters!)
            .GetOrAdd((entityType, tableAlias), key => QueryWriteFilter.Create(services, key.EntityType, key.Alias));

    /// <summary>
    /// Adds the values computed per execution to the extracted ones and fixes the values of the lists, before anything (the
    /// SQL text of a list depends on its values) reads them.
    /// </summary>
    private static void CompleteValues(RuntimeParameter[] parameters, string[] collections, QueryContext queryContext)
    {
        var values = queryContext.ParameterValues;
        foreach (var parameter in parameters)
        {
            values.Set(parameter.Name, parameter.Compute(queryContext.Context, values));
        }

        values.CopySequences(collections);
    }

    private (QueryPlan Plan, QueryContext QueryContext) Prepare(MicroContext context, Expression query)
    {
        using var errors = TranslationErrors.ShowValues(context.Options.IsSensitiveDataLoggingEnabled);
        var shapes = _shapes;
        var analysis = _useShapes ? QueryShapeCache.Analyze(query, context) : null;
        try
        {
            if (analysis is { } shape)
            {
                if (shapes.Find(query, shape) is { } entry && TryEvaluate(entry, query, shape.Slots, context) is { } cached)
                {
                    entry.Plan.ClientEvaluation?.EnsureAllowed(context.Options);
                    var hit = new QueryContext(context, cached);
                    CompleteValues(entry.Plan.RuntimeParameters, entry.Plan.CollectionParameters, hit);
                    return (entry.Plan, hit);
                }

                shapes.RecordMiss();
            }

            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            var sources = analysis is null ? null : new List<(Expression, Expression?)>();
            var parameterized = ParameterExtractor.Extract(query, context, values, sources);
            var plan = _cache.GetOrAdd(parameterized, _compile, context.Options.Logger, out var reused);
            if (analysis is { } added)
            {
                shapes.TryAdd(query, added, sources!, values.Keys, values.Count, plan, context.Options.Logger);
            }
            else if (reused)
            {
                _useShapes = true;
            }

            plan.ClientEvaluation?.EnsureAllowed(context.Options);
            var queryContext = new QueryContext(context, ParameterValues.From(values, plan.RuntimeParameters.Length));
            CompleteValues(plan.RuntimeParameters, plan.CollectionParameters, queryContext);
            return (plan, queryContext);
        }
        finally
        {
            analysis?.Release();
        }
    }

    /// <summary>
    /// The parameter values of a cached shape, evaluated from its slots as the extractor would; <see langword="null"/>
    /// when a captured query no longer has the cached root, which changes the shape, or belongs to another context
    /// instance (the regular path runs then, and rejects that, A-5).
    /// </summary>
    private static ParameterValues? TryEvaluate(QueryShapeCache.Entry entry, Expression query, List<Expression> slots, MicroContext context)
    {
        var values = new object?[entry.Names.Length];
        var next = 0;
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            var value = ParameterExtractor.EvaluateValue(slot, query);
            var inlines = ParameterExtractor.IsQuery(value) && typeof(IQueryable).IsAssignableFrom(slot.Type);
            if (entry.Kinds[i] == QueryShapeCache.SlotKind.InlinedRoot)
            {
                if (!inlines
                    || ((IQueryable)value!).Expression is not EntityQueryRootExpression root
                    || !entry.Inlined[i]!.Equals(root)
                    || (root.Context is { } owner && !ReferenceEquals(owner, context)))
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
/// Caches compiled query and write plans by the structural shape of the parameterized expression (QRY-10). Bounded (A-2):
/// past <see cref="Capacity"/> plans (queries built from unbounded inputs, e.g. dynamic expression trees) the least
/// recently used plans are evicted (<see cref="ClockRing{T}"/>), a warning is logged once and misses are counted
/// (<c>rarugitu.efmicro.query.cache.misses</c>). Hits take no lock.
/// </summary>
internal sealed class PlanCache<TPlan> : IObservedQueryCache
    where TPlan : class
{
    internal const int MaxEntries = 10_000;
    private readonly ConcurrentDictionary<Expression, Node> _plans = new(ExpressionEqualityComparer.Instance);
    private readonly ClockRing<Node> _ring = new();
    private readonly Lock _sync = new();
    private readonly QueryCacheInfo _info;
    private int _compiled;

    public PlanCache(QueryCacheInfo? info = null, int capacity = MaxEntries)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _info = info ?? QueryCacheInfo.Unnamed("query_plan");
        Capacity = capacity;
    }

    public int Capacity { get; }

    public int CompiledCount => _compiled;

    public int Count => _plans.Count;

    string IObservedQueryCache.Kind => _info.Kind;

    string IObservedQueryCache.ContextName => _info.ContextName;

    string IObservedQueryCache.DbSystemName => _info.DbSystemName;

    /// <summary>
    /// The plan of <paramref name="query"/>, compiled on a miss. <paramref name="logger"/> receives the one-time warning when
    /// the cache is full.
    /// </summary>
    public TPlan GetOrAdd(Expression query, Func<Expression, TPlan> compile, Diagnostics.MicroLogger? logger = null)
        => GetOrAdd(query, compile, logger, out _);

    /// <summary>
    /// The plan of <paramref name="query"/>, compiled on a miss; <paramref name="reused"/> tells whether it was cached.
    /// <paramref name="logger"/> receives the one-time warning when the cache is full.
    /// </summary>
    public TPlan GetOrAdd(Expression query, Func<Expression, TPlan> compile, Diagnostics.MicroLogger? logger, out bool reused)
    {
        if (_plans.TryGetValue(query, out var node))
        {
            node.Touch();
            reused = true;
            return node.Plan;
        }

        reused = false;

        Diagnostics.MicroTelemetry.RecordCacheMiss(this);
        var plan = compile(query);
        Interlocked.Increment(ref _compiled);
        Node? evicted;
        lock (_sync)
        {
            if (_plans.TryGetValue(query, out var existing))
            {
                // Compiled concurrently by another thread: keep the cached plan.
                existing.Touch();
                return existing.Plan;
            }

            var added = new Node(query, plan);
            evicted = _ring.Add(added, Capacity);
            if (evicted is not null)
            {
                _plans.TryRemove(new KeyValuePair<Expression, Node>(evicted.Key, evicted));
            }

            _plans[query] = added;
        }

        if (evicted is not null)
        {
            _info.WarnFull(logger, Capacity);
        }

        return plan;
    }

    private sealed class Node(Expression key, TPlan plan) : CacheEntry
    {
        public Expression Key { get; } = key;

        public TPlan Plan { get; } = plan;
    }
}
