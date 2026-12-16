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
}
