using System.Linq.Expressions;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.Tests;

internal static class TestHelpers
{
    /// <summary>Renders the SQL of a query ending in a terminal operator, e.g. <c>q => q.Count()</c>, without executing it.</summary>
    public static string Sql<T, TResult>(this IQueryable<T> query, Expression<Func<IQueryable<T>, TResult>> terminal)
    {
        var provider = (MicroQueryProvider)query.Provider;
        var body = new ReplaceParameter(terminal.Parameters[0], query.Expression).Visit(terminal.Body);
        return provider.Context.Services.QueryPipeline.ToQueryString(provider.Context, body);
    }

    /// <summary>The INSERT statement EF Micro uses for <typeparamref name="TEntity"/>.</summary>
    public static string InsertSql<TEntity>(this MicroContext context)
        => ((UpdatePipeline)context.Services.UpdatePipeline).CreateInsertPlan(context.Model.GetEntityType(typeof(TEntity))).Sql.CommandText;

    public static IEntityType Entity<TEntity>(this MicroContext context) => context.Model.GetEntityType(typeof(TEntity));

    public static IProperty Property<TEntity>(this MicroContext context, string name)
        => context.Entity<TEntity>().ColumnProperties.Single(p => p.Name == name && p.ComplexPath.Count == 0);

    public static int CompiledPlans(this MicroContext context) => ((QueryPipeline)context.Services.QueryPipeline).CompiledPlanCount;

    private sealed class ReplaceParameter(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? replacement : node;
    }
}

/// <summary>
/// Tests that assert on the per-context-type plan count (<see cref="TestHelpers.CompiledPlans"/>) must not run while other
/// classes compile plans for the same context type, or the count changes under them.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PlanCacheCollection
{
    public const string Name = "Plan cache (not parallel)";
}
