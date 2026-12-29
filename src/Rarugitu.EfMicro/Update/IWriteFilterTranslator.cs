using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query;
using Rarugitu.EfMicro.Query.Sql;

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
    /// that SQL names <paramref name="tableAlias"/> (its alias, or the table's own name), or returns <see langword="null"/> when the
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
/// The current <see cref="IWriteFilterTranslator"/>: delegates to the query pipeline
/// (<see cref="IQueryPipeline.TranslateWriteFilters"/>), which translates the filters with the query translator and
/// caches the result per entity type and alias. Filters that use navigations are rejected with
/// <see cref="NotSupportedException"/>.
/// </summary>
internal sealed class WriteFilterTranslator(ContextServices services) : IWriteFilterTranslator
{
    public WriteFilter? Translate(IEntityType entityType, string tableAlias, MicroContext context)
        => services.QueryPipeline.TranslateWriteFilters(entityType, tableAlias);
}
