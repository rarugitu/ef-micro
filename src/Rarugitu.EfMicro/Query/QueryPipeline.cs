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
    private readonly PlanCache<QueryPlan> _cache = new();
    private readonly PlanCache<WritePlan> _writeCache = new();
    private readonly ConcurrentDictionary<(Metadata.IEntityType EntityType, string Alias), Update.WriteFilter?> _writeFilters = new();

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
        var queryContext = new QueryContext(context, values);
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
        var queryContext = new QueryContext(context, values);
        ComputeRuntimeParameters(plan.RuntimeParameters, queryContext);
        return await QueryExecutor.ExecuteNonQueryAsync(plan, queryContext, cancellationToken).ConfigureAwait(false);
    }

    private WritePlan CompileWrite(Expression command)
    {
        var compilationContext = new QueryCompilationContext(services);
        var preprocessed = new QueryPreprocessor(compilationContext).Process(command);
        var translator = new QueryTranslator(compilationContext);
        var sqlCommand = translator.TranslateWrite(preprocessed);
        sqlCommand = (SqlCommandExpression)new TypeMappingFinalizer(services.Provider.SqlExpressionFactory).Visit(sqlCommand)!;
        sqlCommand = WritePlan.PostProcess(sqlCommand, services.Provider);
        return new WritePlan(sqlCommand, services.Provider, compilationContext.RuntimeParameters.Values.ToArray());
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

        var values = (Dictionary<string, object?>)queryContext.ParameterValues;
        foreach (var parameter in parameters)
        {
            values[parameter.Name] = parameter.Compute(queryContext.Context, values);
        }
    }

    private (QueryPlan Plan, QueryContext QueryContext) Prepare(MicroContext context, Expression query)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var parameterized = ParameterExtractor.Extract(query, context, values);
        var plan = _cache.GetOrAdd(parameterized, Compile);
        var queryContext = new QueryContext(context, values);
        ComputeRuntimeParameters(plan.RuntimeParameters, queryContext);
        return (plan, queryContext);
    }

    private QueryPlan Compile(Expression query)
    {
        var compilationContext = new QueryCompilationContext(services);
        var preprocessed = new QueryPreprocessor(compilationContext).Process(query);
        var translator = new QueryTranslator(compilationContext);
        var shaped = translator.Translate(preprocessed);
        return new PlanCompiler(translator).Compile(shaped);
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
