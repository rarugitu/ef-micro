using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// The query pipeline behind <c>MicroSet&lt;T&gt;</c>, the query provider and <c>MicroQueryableExtensions</c>
/// (ARCHITECTURE.md §6). Owned by the Query area; implemented by <see cref="QueryPipeline"/>.
/// </summary>
internal interface IQueryPipeline
{
    /// <summary>Executes a sequence query synchronously (QRY-5: sync enumeration).</summary>
    IEnumerable<TResult> Enumerate<TResult>(MicroContext context, Expression query);

    /// <summary>Executes a sequence query, streaming results (QRY-5).</summary>
    IAsyncEnumerable<TResult> EnumerateAsync<TResult>(MicroContext context, Expression query, CancellationToken cancellationToken = default);

    /// <summary>Executes a query ending in a single-result operator (First, Count, ...).</summary>
    TResult Execute<TResult>(MicroContext context, Expression query);

    /// <summary>Executes a query ending in a single-result operator asynchronously.</summary>
    Task<TResult> ExecuteAsync<TResult>(MicroContext context, Expression query, CancellationToken cancellationToken);

    /// <summary>Renders the SQL for a query, with parameter declarations (QRY-11).</summary>
    string ToQueryString(MicroContext context, Expression query);

    /// <summary>Set-based delete (WRT-5).</summary>
    Task<int> ExecuteDeleteAsync(MicroContext context, Expression query, CancellationToken cancellationToken);

    /// <summary>Set-based update (WRT-5).</summary>
    Task<int> ExecuteUpdateAsync(MicroContext context, Expression query, IReadOnlyList<UpdateSetter> setters, CancellationToken cancellationToken);

    /// <summary>
    /// FLT-5: the entity type's query filters marked <c>applyToWrites</c>, translated to a predicate over one table with
    /// alias <paramref name="tableAlias"/> (empty: unqualified columns), for single-row UPDATE/DELETE commands. Context
    /// members the filters capture become parameters computed per context instance. <see langword="null"/> when no
    /// write filter applies (or all are ignored).
    /// </summary>
    Translation.WriteFilter? TranslateWriteFilters(Metadata.IEntityType entityType, string tableAlias);
}
