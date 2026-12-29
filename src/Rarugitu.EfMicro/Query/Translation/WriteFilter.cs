using System.Linq.Expressions;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// FLT-5: the <c>applyToWrites</c> query filters of an entity type as a predicate over a single table, for the
/// single-row UPDATE/DELETE commands of the update pipeline. Obtained through
/// <c>IQueryPipeline.TranslateWriteFilters(entityType, tableAlias)</c>; cached and immutable.
/// </summary>
/// <remarks>
/// The predicate is not post-processed (the caller post-processes its whole WHERE clause). Its parameters are named
/// <c>__ef_filter_*</c>, so they never collide with the update pipeline's own; their values for an executing context
/// come from <see cref="AddParameterValues"/> (FLT-3: each context instance has its own values).
/// </remarks>
internal sealed class QueryWriteFilter : Update.WriteFilter
{
    private readonly RuntimeParameter[] _runtimeParameters;

    private QueryWriteFilter(SqlExpression predicate, RuntimeParameter[] runtimeParameters)
        : base(predicate)
        => _runtimeParameters = runtimeParameters;

    public override void AddParameterValues(MicroContext context, IDictionary<string, object?> values)
    {
        var computed = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var parameter in _runtimeParameters)
        {
            var value = parameter.Compute(context, computed);
            computed[parameter.Name] = value;
            values[parameter.Name] = value;
        }
    }

    internal static QueryWriteFilter? Create(ContextServices services, IEntityType entityType, string tableAlias)
    {
        if (!entityType.QueryFilters.Any(f => f.ApplyToWrites))
        {
            return null;
        }

        foreach (var filter in entityType.QueryFilters.Where(f => f.ApplyToWrites))
        {
            NavigationFinder.ThrowIfUsesNavigations(filter);
        }

        // A table of a subquery with the same name would capture the filter's references to the written row.
        var context = new QueryCompilationContext(services);
        context.ReserveTableAlias(tableAlias);
        var translator = new QueryTranslator(context);
        var owner = new ShapedQuery(new SelectExpression([], [new TableExpression(entityType.TableName, entityType.Schema, tableAlias)]), Expression.Empty());
        var columns = new Dictionary<IProperty, SqlExpression>(ReferenceEqualityComparer.Instance);
        foreach (var property in entityType.ColumnProperties)
        {
            var nullable = property.IsNullable || property.ComplexPath.Any(c => c.IsNullable);
            columns[property] = new ColumnExpression(property.ColumnName, tableAlias, property.ClrType, property.TypeMapping, nullable);
        }

        var binding = new EntityBinding(entityType, columns, isNullable: false, owner);
        owner.Projection = binding;
        SqlExpression? predicate;
        try
        {
            predicate = translator.TranslateFilters(binding, f => f.ApplyToWrites);
        }
        catch (InvalidOperationException e)
        {
            throw new NotSupportedException(
                $"EF Micro: a query filter on '{entityType.DisplayName}' is applied to writes (applyToWrites: true) but cannot be translated for UpdateAsync/DeleteAsync: {e.Message}",
                e);
        }

        if (predicate is null)
        {
            return null;
        }

        if (owner.Select.Tables.Count > 1)
        {
            throw new NotSupportedException(
                $"EF Micro: a query filter on '{entityType.DisplayName}' is applied to writes (applyToWrites: true) but uses a navigation (FLT-5). "
                + "Write-applied filters can use only the entity's own columns, context members and captured values. Filter on the foreign key property instead, or remove applyToWrites.");
        }

        predicate = new TypeMappingFinalizer(services.Provider.SqlExpressionFactory).Visit(predicate)!;
        predicate = new ConstantParameterizer(context, collections: false).Visit(predicate);
        return new QueryWriteFilter(predicate, context.RuntimeParameters.Values.ToArray());
    }

    /// <summary>Rejects filters that reach other entities through navigations (UPDATE/DELETE by key cannot join).</summary>
    private sealed class NavigationFinder(IQueryFilter filter) : ExpressionVisitor
    {
        public static void ThrowIfUsesNavigations(IQueryFilter filter) => new NavigationFinder(filter).Visit(filter.Filter.Body);

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression is ParameterExpression parameter
                && parameter == filter.Filter.Parameters[0]
                && filter.EntityType.FindNavigation(node.Member.Name) is { } navigation)
            {
                throw new NotSupportedException(
                    $"EF Micro: the query filter {(filter.Name is null ? "(unnamed)" : $"'{filter.Name}'")} on '{filter.EntityType.DisplayName}' is applied to writes (applyToWrites: true) but uses the navigation '{navigation.Name}' (FLT-5). "
                    + "Write-applied filters can use only the entity's own columns, context members and captured values. Filter on the foreign key property instead, or remove applyToWrites.");
            }

            return base.VisitMember(node);
        }
    }
}
