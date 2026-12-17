using System.Collections;
using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query;

/// <summary>The <see cref="IQueryProvider"/> of a context instance. Thin: it delegates to <see cref="IQueryPipeline"/>.</summary>
internal sealed class MicroQueryProvider(MicroContext context) : IQueryProvider
{
    public MicroContext Context { get; } = context;

    private IQueryPipeline Pipeline => Context.Services.QueryPipeline;

    public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => new MicroQueryable<TElement>(this, expression);

    /// <summary>
    /// Not supported: creating a query whose element type is known only at run time needs runtime generic instantiation,
    /// which is not NativeAOT-safe. This is what non-generic <c>Queryable</c> calls and dynamic LINQ libraries use.
    /// </summary>
    public IQueryable CreateQuery(Expression expression)
        => throw new NotSupportedException(
            "EF Micro: the non-generic IQueryProvider.CreateQuery(Expression) is not supported, because creating a query whose element type is known only at run time "
            + "needs runtime generic instantiation, which is not NativeAOT-safe. Use the generic IQueryProvider.CreateQuery<TElement>(Expression) or the generic "
            + "System.Linq.Queryable operators (Where<T>, Select<T, TResult>, ...). Libraries that build queries with non-generic calls (for example dynamic LINQ "
            + "libraries) are not supported.");

    public TResult Execute<TResult>(Expression expression) => Pipeline.Execute<TResult>(Context, expression);

    /// <summary>Not supported, like <see cref="CreateQuery(Expression)"/>: the result type would be known only at run time.</summary>
    public object? Execute(Expression expression)
        => throw new NotSupportedException(
            "EF Micro: the non-generic IQueryProvider.Execute(Expression) is not supported, because executing a query whose result type is known only at run time "
            + "needs runtime generic instantiation, which is not NativeAOT-safe. Use the generic IQueryProvider.Execute<TResult>(Expression) or the generic "
            + "System.Linq.Queryable operators (Count<T>, First<T>, ...) and their async versions.");

    public Task<TResult> ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken)
        => Pipeline.ExecuteAsync<TResult>(Context, expression, cancellationToken);

    public IEnumerable<TResult> Enumerate<TResult>(Expression expression) => Pipeline.Enumerate<TResult>(Context, expression);

    public IAsyncEnumerable<TResult> EnumerateAsync<TResult>(Expression expression, CancellationToken cancellationToken)
        => Pipeline.EnumerateAsync<TResult>(Context, expression, cancellationToken);

    public string ToQueryString(Expression expression) => Pipeline.ToQueryString(Context, expression);

    public Task<int> ExecuteDeleteAsync(Expression expression, CancellationToken cancellationToken)
        => Pipeline.ExecuteDeleteAsync(Context, expression, cancellationToken);

    public Task<int> ExecuteUpdateAsync(Expression expression, IReadOnlyList<UpdateSetter> setters, CancellationToken cancellationToken)
        => Pipeline.ExecuteUpdateAsync(Context, expression, setters, cancellationToken);
}

/// <summary>A composed query over a context.</summary>
internal class MicroQueryable<TElement>(MicroQueryProvider provider, Expression expression)
    : IOrderedQueryable<TElement>, IAsyncEnumerable<TElement>
{
    public Type ElementType => typeof(TElement);

    public Expression Expression { get; } = expression;

    public IQueryProvider Provider => provider;

    public IEnumerator<TElement> GetEnumerator() => provider.Enumerate<TElement>(Expression).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public IAsyncEnumerator<TElement> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        => provider.EnumerateAsync<TElement>(Expression, cancellationToken).GetAsyncEnumerator(cancellationToken);

    public override string ToString() => ExpressionPrinter.Print(Expression, int.MaxValue);
}

/// <summary>The result of <c>Include</c>, which <c>ThenInclude</c> continues from.</summary>
internal sealed class IncludableQueryable<TEntity, TProperty>(IQueryable<TEntity> queryable)
    : IIncludableQueryable<TEntity, TProperty>, IAsyncEnumerable<TEntity>
{
    public Type ElementType => queryable.ElementType;

    public Expression Expression => queryable.Expression;

    public IQueryProvider Provider => queryable.Provider;

    public IEnumerator<TEntity> GetEnumerator() => queryable.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public IAsyncEnumerator<TEntity> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        => ((IAsyncEnumerable<TEntity>)queryable).GetAsyncEnumerator(cancellationToken);
}
