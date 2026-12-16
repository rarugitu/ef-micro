using System.Linq.Expressions;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Query.Translation;

namespace Rarugitu.EfMicro.Update;

/// <summary>
/// Translates the query filters marked <c>applyToWrites: true</c> into the WHERE clause of <c>UpdateAsync</c> and
/// <c>DeleteAsync</c> (FLT-5). Inserts never apply filters (FLT-6).
/// </summary>
/// <remarks>
/// The translation is done once per entity type and cached in the write plan; only the parameter values (e.g. the
/// tenant taken from the executing context, FLT-3) are evaluated per execution through
/// <see cref="WriteFilter.AddParameterValues"/>.
/// </remarks>
internal interface IWriteFilterTranslator
{
    /// <summary>
    /// Translates <paramref name="entityType"/>'s write-applied filters into one predicate over columns of the table
    /// aliased <paramref name="tableAlias"/> (empty for unqualified columns), or returns <see langword="null"/> when the
    /// entity type has none. <paramref name="context"/> is used to evaluate the parameter values of this first call.
    /// </summary>
    WriteFilter? Translate(IEntityType entityType, string tableAlias, MicroContext context);
}

/// <summary>A translated write filter: the predicate, and how to evaluate its parameters for an executing context.</summary>
internal abstract class WriteFilter(SqlExpression predicate)
{
    /// <summary>The filter predicate. Its <see cref="SqlParameterExpression"/>s are filled by <see cref="AddParameterValues"/>.</summary>
    public SqlExpression Predicate { get; } = predicate;

    /// <summary>Evaluates the filter's parameters (context members, captured values) for <paramref name="context"/>.</summary>
    public abstract void AddParameterValues(MicroContext context, IDictionary<string, object?> values);
}

/// <summary>
/// The current <see cref="IWriteFilterTranslator"/>: reuses the query pipeline's parameter extraction (which rebinds the
/// model-building context to the executing one, FLT-3) and its scalar translator. Supports filters over the entity's own
/// columns (including complex type members), context members and captured values; filters that use navigations are
/// rejected with <see cref="NotSupportedException"/>.
/// </summary>
internal sealed class WriteFilterTranslator(ContextServices services) : IWriteFilterTranslator
{
    public WriteFilter? Translate(IEntityType entityType, string tableAlias, MicroContext context)
    {
        var filters = entityType.QueryFilters.Where(f => f.ApplyToWrites).ToArray();
        if (filters.Length == 0)
        {
            return null;
        }

        foreach (var filter in filters)
        {
            NavigationFinder.ThrowIfUsesNavigations(filter);
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var lambdas = Extract(filters, context, values);
        var compilation = new QueryCompilationContext(services);
        var translator = new SqlTranslator(compilation);
        var source = new EntityProjection(entityType, tableAlias);
        SqlExpression? predicate = null;
        for (var i = 0; i < lambdas.Length; i++)
        {
            SqlExpression translated;
            try
            {
                translated = translator.TranslatePredicate(lambdas[i], source);
            }
            catch (Exception e) when (e is InvalidOperationException or NotImplementedException)
            {
                throw new NotSupportedException(
                    $"EF Micro: the query filter {FilterName(filters[i])} on '{entityType.DisplayName}' is applied to writes (applyToWrites: true) but cannot be translated for UpdateAsync/DeleteAsync: {e.Message}",
                    e);
            }

            predicate = compilation.SqlFactory.AndAlsoOptional(predicate, translated);
        }

        return new ExtractedWriteFilter(predicate!, filters);
    }

    private static LambdaExpression[] Extract(IQueryFilter[] filters, MicroContext context, Dictionary<string, object?> values)
    {
        var result = new LambdaExpression[filters.Length];
        for (var i = 0; i < filters.Length; i++)
        {
            result[i] = (LambdaExpression)ParameterExtractor.Extract(filters[i].Filter, context, values);
        }

        return result;
    }

    private static string FilterName(IQueryFilter filter) => filter.Name is null ? "(unnamed)" : $"'{filter.Name}'";

    private sealed class ExtractedWriteFilter(SqlExpression predicate, IQueryFilter[] filters) : WriteFilter(predicate)
    {
        public override void AddParameterValues(MicroContext context, IDictionary<string, object?> values)
        {
            // Extraction names parameters by position, so re-extracting yields the names used in the cached predicate.
            var extracted = new Dictionary<string, object?>(StringComparer.Ordinal);
            Extract(filters, context, extracted);
            foreach (var (name, value) in extracted)
            {
                values[name] = value;
            }
        }
    }

    /// <summary>Rejects filters that reach other entities through navigations (a join is not possible in UPDATE/DELETE by key).</summary>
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
                    $"EF Micro: the query filter {FilterName(filter)} on '{filter.EntityType.DisplayName}' is applied to writes (applyToWrites: true) but uses the navigation '{navigation.Name}'. "
                    + "Write-applied filters can use only the entity's own columns, context members and captured values. Filter on the foreign key property instead, or remove applyToWrites.");
            }

            return base.VisitMember(node);
        }
    }
}
