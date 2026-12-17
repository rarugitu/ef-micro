using Rarugitu.EfMicro.Query;

namespace Rarugitu.EfMicro.Tests.Queries;

internal static class QueryTestHelpers
{
    /// <summary>The SQL of <c>ExecuteDeleteAsync</c> on <paramref name="query"/>, without executing it.</summary>
    public static string DeleteSql<T>(this IQueryable<T> query)
    {
        var provider = (MicroQueryProvider)query.Provider;
        return ((QueryPipeline)provider.Context.Services.QueryPipeline).ToWriteQueryString(provider.Context, query.Expression, null);
    }

    /// <summary>The SQL of <c>ExecuteUpdateAsync</c> on <paramref name="query"/>, without executing it.</summary>
    public static string UpdateSql<T>(this IQueryable<T> query, Action<UpdateSettersBuilder<T>> setters)
    {
        var provider = (MicroQueryProvider)query.Provider;
        var builder = new UpdateSettersBuilder<T>();
        setters(builder);
        return ((QueryPipeline)provider.Context.Services.QueryPipeline).ToWriteQueryString(provider.Context, query.Expression, builder.Setters);
    }

    /// <summary>The number of query plans compiled so far for the context's model (QRY-10).</summary>
    public static int PlanCount(this MicroContext context) => ((QueryPipeline)context.Services.QueryPipeline).CompiledPlanCount;

    /// <summary>The number of query shapes cached for the context's model (QRY-10).</summary>
    public static int ShapeCount(this MicroContext context) => ((QueryPipeline)context.Services.QueryPipeline).CachedShapeCount;

    /// <summary>
    /// Makes the context's queries use the shape cache from the next query on. A pipeline otherwise starts using it when a
    /// query plan is first reused; tests of the shape cache call this, so their first executions go through it.
    /// </summary>
    public static void UseShapeCache(this MicroContext context) => ((QueryPipeline)context.Services.QueryPipeline).UseShapeCache();
}
