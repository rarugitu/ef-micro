using System.Linq.Expressions;
using System.Reflection;
using Rarugitu.EfMicro.Query;

namespace Rarugitu.EfMicro;

/// <summary>
/// Async LINQ operators and EF Micro query modifiers, with EF Core 10 names and signatures (QRY-5, QRY-11, QRY-12,
/// REL-3, FLT-4, WRT-5). Each operator builds the matching <see cref="Queryable"/> call and hands it to the query
/// pipeline; nothing here translates or executes SQL itself.
/// </summary>
public static class MicroQueryableExtensions
{
    // ------------------------------------------------------------------ streaming and materialization

    /// <summary>Returns the query as an async stream (<c>await foreach</c>).</summary>
    public static IAsyncEnumerable<TSource> AsAsyncEnumerable<TSource>(this IQueryable<TSource> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source is IAsyncEnumerable<TSource> asyncEnumerable)
        {
            return asyncEnumerable;
        }

        if (source.Provider is MicroQueryProvider provider)
        {
            // MicroSet<T> streams but does not implement IAsyncEnumerable<T> (see its remarks).
            return new MicroQueryable<TSource>(provider, source.Expression);
        }

        throw new InvalidOperationException(
            $"EF Micro: the source 'IQueryable<{typeof(TSource).Name}>' does not come from a MicroContext, so it cannot be executed asynchronously. Only queries that start from a MicroSet<T> support async operators.");
    }

    public static async Task<List<TSource>> ToListAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
    {
        var list = new List<TSource>();
        await foreach (var element in source.AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            list.Add(element);
        }

        return list;
    }

    public static async Task<TSource[]> ToArrayAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => [.. await source.ToListAsync(cancellationToken).ConfigureAwait(false)];

    public static Task<Dictionary<TKey, TSource>> ToDictionaryAsync<TSource, TKey>(
        this IQueryable<TSource> source,
        Func<TSource, TKey> keySelector,
        CancellationToken cancellationToken = default)
        where TKey : notnull
        => ToDictionaryAsync(source, keySelector, static e => e, comparer: null, cancellationToken);

    public static Task<Dictionary<TKey, TSource>> ToDictionaryAsync<TSource, TKey>(
        this IQueryable<TSource> source,
        Func<TSource, TKey> keySelector,
        IEqualityComparer<TKey> comparer,
        CancellationToken cancellationToken = default)
        where TKey : notnull
        => ToDictionaryAsync(source, keySelector, static e => e, comparer, cancellationToken);

    public static Task<Dictionary<TKey, TElement>> ToDictionaryAsync<TSource, TKey, TElement>(
        this IQueryable<TSource> source,
        Func<TSource, TKey> keySelector,
        Func<TSource, TElement> elementSelector,
        CancellationToken cancellationToken = default)
        where TKey : notnull
        => ToDictionaryAsync(source, keySelector, elementSelector, comparer: null, cancellationToken);

    public static async Task<Dictionary<TKey, TElement>> ToDictionaryAsync<TSource, TKey, TElement>(
        this IQueryable<TSource> source,
        Func<TSource, TKey> keySelector,
        Func<TSource, TElement> elementSelector,
        IEqualityComparer<TKey>? comparer,
        CancellationToken cancellationToken = default)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(keySelector);
        ArgumentNullException.ThrowIfNull(elementSelector);
        var dictionary = new Dictionary<TKey, TElement>(comparer);
        await foreach (var element in source.AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            dictionary.Add(keySelector(element), elementSelector(element));
        }

        return dictionary;
    }

    /// <summary>Runs <paramref name="action"/> for each element as it streams in.</summary>
    public static async Task ForEachAsync<T>(this IQueryable<T> source, Action<T> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        await foreach (var element in source.AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            action(element);
        }
    }

    // ------------------------------------------------------------------ single results and aggregates

    public static Task<TSource> FirstAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource>(Operators<TSource>.First ??= new Func<IQueryable<TSource>, TSource>(Queryable.First).Method, source, cancellationToken);

    public static Task<TSource> FirstAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, bool>> predicate, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource>(Operators<TSource>.FirstPredicate ??= new Func<IQueryable<TSource>, Expression<Func<TSource, bool>>, TSource>(Queryable.First).Method, source, cancellationToken, Quote(predicate));

    public static Task<TSource?> FirstOrDefaultAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource?>(Operators<TSource>.FirstOrDefault ??= new Func<IQueryable<TSource>, TSource?>(Queryable.FirstOrDefault).Method, source, cancellationToken);

    public static Task<TSource?> FirstOrDefaultAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, bool>> predicate, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource?>(Operators<TSource>.FirstOrDefaultPredicate ??= new Func<IQueryable<TSource>, Expression<Func<TSource, bool>>, TSource?>(Queryable.FirstOrDefault).Method, source, cancellationToken, Quote(predicate));

    public static Task<TSource> SingleAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource>(Operators<TSource>.Single ??= new Func<IQueryable<TSource>, TSource>(Queryable.Single).Method, source, cancellationToken);

    public static Task<TSource> SingleAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, bool>> predicate, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource>(Operators<TSource>.SinglePredicate ??= new Func<IQueryable<TSource>, Expression<Func<TSource, bool>>, TSource>(Queryable.Single).Method, source, cancellationToken, Quote(predicate));

    public static Task<TSource?> SingleOrDefaultAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource?>(Operators<TSource>.SingleOrDefault ??= new Func<IQueryable<TSource>, TSource?>(Queryable.SingleOrDefault).Method, source, cancellationToken);

    public static Task<TSource?> SingleOrDefaultAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, bool>> predicate, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource?>(Operators<TSource>.SingleOrDefaultPredicate ??= new Func<IQueryable<TSource>, Expression<Func<TSource, bool>>, TSource?>(Queryable.SingleOrDefault).Method, source, cancellationToken, Quote(predicate));

    public static Task<TSource> LastAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource>(Operators<TSource>.Last ??= new Func<IQueryable<TSource>, TSource>(Queryable.Last).Method, source, cancellationToken);

    public static Task<TSource> LastAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, bool>> predicate, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource>(Operators<TSource>.LastPredicate ??= new Func<IQueryable<TSource>, Expression<Func<TSource, bool>>, TSource>(Queryable.Last).Method, source, cancellationToken, Quote(predicate));

    public static Task<TSource?> LastOrDefaultAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource?>(Operators<TSource>.LastOrDefault ??= new Func<IQueryable<TSource>, TSource?>(Queryable.LastOrDefault).Method, source, cancellationToken);

    public static Task<TSource?> LastOrDefaultAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, bool>> predicate, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource?>(Operators<TSource>.LastOrDefaultPredicate ??= new Func<IQueryable<TSource>, Expression<Func<TSource, bool>>, TSource?>(Queryable.LastOrDefault).Method, source, cancellationToken, Quote(predicate));

    public static Task<bool> AnyAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, bool>(Operators<TSource>.Any ??= new Func<IQueryable<TSource>, bool>(Queryable.Any).Method, source, cancellationToken);

    public static Task<bool> AnyAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, bool>> predicate, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, bool>(Operators<TSource>.AnyPredicate ??= new Func<IQueryable<TSource>, Expression<Func<TSource, bool>>, bool>(Queryable.Any).Method, source, cancellationToken, Quote(predicate));

    public static Task<bool> AllAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, bool>> predicate, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, bool>(Operators<TSource>.AllPredicate ??= new Func<IQueryable<TSource>, Expression<Func<TSource, bool>>, bool>(Queryable.All).Method, source, cancellationToken, Quote(predicate));

    public static Task<int> CountAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, int>(Operators<TSource>.Count ??= new Func<IQueryable<TSource>, int>(Queryable.Count).Method, source, cancellationToken);

    public static Task<int> CountAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, bool>> predicate, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, int>(Operators<TSource>.CountPredicate ??= new Func<IQueryable<TSource>, Expression<Func<TSource, bool>>, int>(Queryable.Count).Method, source, cancellationToken, Quote(predicate));

    public static Task<long> LongCountAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, long>(Operators<TSource>.LongCount ??= new Func<IQueryable<TSource>, long>(Queryable.LongCount).Method, source, cancellationToken);

    public static Task<long> LongCountAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, bool>> predicate, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, long>(Operators<TSource>.LongCountPredicate ??= new Func<IQueryable<TSource>, Expression<Func<TSource, bool>>, long>(Queryable.LongCount).Method, source, cancellationToken, Quote(predicate));

    public static Task<TSource> MinAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource>(Operators<TSource>.Min ??= new Func<IQueryable<TSource>, TSource?>(Queryable.Min).Method, source, cancellationToken);

    public static Task<TResult> MinAsync<TSource, TResult>(this IQueryable<TSource> source, Expression<Func<TSource, TResult>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TResult>(new Func<IQueryable<TSource>, Expression<Func<TSource, TResult>>, TResult?>(Queryable.Min).Method, source, cancellationToken, Quote(selector));

    public static Task<TSource> MaxAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TSource>(Operators<TSource>.Max ??= new Func<IQueryable<TSource>, TSource?>(Queryable.Max).Method, source, cancellationToken);

    public static Task<TResult> MaxAsync<TSource, TResult>(this IQueryable<TSource> source, Expression<Func<TSource, TResult>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, TResult>(new Func<IQueryable<TSource>, Expression<Func<TSource, TResult>>, TResult?>(Queryable.Max).Method, source, cancellationToken, Quote(selector));

    /// <summary>Whether the query's results contain <paramref name="item"/> (sent as a parameter).</summary>
    public static Task<bool> ContainsAsync<TSource>(this IQueryable<TSource> source, TSource item, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, bool>(new Func<IQueryable<TSource>, TSource, bool>(Queryable.Contains).Method, source, cancellationToken, ParameterizedValue.Create(item));

    public static Task<decimal> SumAsync(this IQueryable<decimal> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<decimal, decimal>(new Func<IQueryable<decimal>, decimal>(Queryable.Sum).Method, source, cancellationToken);

    public static Task<decimal> SumAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, decimal>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, decimal>(new Func<IQueryable<TSource>, Expression<Func<TSource, decimal>>, decimal>(Queryable.Sum).Method, source, cancellationToken, Quote(selector));

    public static Task<decimal> AverageAsync(this IQueryable<decimal> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<decimal, decimal>(new Func<IQueryable<decimal>, decimal>(Queryable.Average).Method, source, cancellationToken);

    public static Task<decimal> AverageAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, decimal>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, decimal>(new Func<IQueryable<TSource>, Expression<Func<TSource, decimal>>, decimal>(Queryable.Average).Method, source, cancellationToken, Quote(selector));

    public static Task<decimal?> SumAsync(this IQueryable<decimal?> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<decimal?, decimal?>(new Func<IQueryable<decimal?>, decimal?>(Queryable.Sum).Method, source, cancellationToken);

    public static Task<decimal?> SumAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, decimal?>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, decimal?>(new Func<IQueryable<TSource>, Expression<Func<TSource, decimal?>>, decimal?>(Queryable.Sum).Method, source, cancellationToken, Quote(selector));

    public static Task<decimal?> AverageAsync(this IQueryable<decimal?> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<decimal?, decimal?>(new Func<IQueryable<decimal?>, decimal?>(Queryable.Average).Method, source, cancellationToken);

    public static Task<decimal?> AverageAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, decimal?>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, decimal?>(new Func<IQueryable<TSource>, Expression<Func<TSource, decimal?>>, decimal?>(Queryable.Average).Method, source, cancellationToken, Quote(selector));

    public static Task<int> SumAsync(this IQueryable<int> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<int, int>(new Func<IQueryable<int>, int>(Queryable.Sum).Method, source, cancellationToken);

    public static Task<int> SumAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, int>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, int>(new Func<IQueryable<TSource>, Expression<Func<TSource, int>>, int>(Queryable.Sum).Method, source, cancellationToken, Quote(selector));

    public static Task<double> AverageAsync(this IQueryable<int> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<int, double>(new Func<IQueryable<int>, double>(Queryable.Average).Method, source, cancellationToken);

    public static Task<double> AverageAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, int>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, double>(new Func<IQueryable<TSource>, Expression<Func<TSource, int>>, double>(Queryable.Average).Method, source, cancellationToken, Quote(selector));

    public static Task<int?> SumAsync(this IQueryable<int?> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<int?, int?>(new Func<IQueryable<int?>, int?>(Queryable.Sum).Method, source, cancellationToken);

    public static Task<int?> SumAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, int?>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, int?>(new Func<IQueryable<TSource>, Expression<Func<TSource, int?>>, int?>(Queryable.Sum).Method, source, cancellationToken, Quote(selector));

    public static Task<double?> AverageAsync(this IQueryable<int?> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<int?, double?>(new Func<IQueryable<int?>, double?>(Queryable.Average).Method, source, cancellationToken);

    public static Task<double?> AverageAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, int?>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, double?>(new Func<IQueryable<TSource>, Expression<Func<TSource, int?>>, double?>(Queryable.Average).Method, source, cancellationToken, Quote(selector));

    public static Task<long> SumAsync(this IQueryable<long> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<long, long>(new Func<IQueryable<long>, long>(Queryable.Sum).Method, source, cancellationToken);

    public static Task<long> SumAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, long>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, long>(new Func<IQueryable<TSource>, Expression<Func<TSource, long>>, long>(Queryable.Sum).Method, source, cancellationToken, Quote(selector));

    public static Task<double> AverageAsync(this IQueryable<long> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<long, double>(new Func<IQueryable<long>, double>(Queryable.Average).Method, source, cancellationToken);

    public static Task<double> AverageAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, long>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, double>(new Func<IQueryable<TSource>, Expression<Func<TSource, long>>, double>(Queryable.Average).Method, source, cancellationToken, Quote(selector));

    public static Task<long?> SumAsync(this IQueryable<long?> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<long?, long?>(new Func<IQueryable<long?>, long?>(Queryable.Sum).Method, source, cancellationToken);

    public static Task<long?> SumAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, long?>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, long?>(new Func<IQueryable<TSource>, Expression<Func<TSource, long?>>, long?>(Queryable.Sum).Method, source, cancellationToken, Quote(selector));

    public static Task<double?> AverageAsync(this IQueryable<long?> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<long?, double?>(new Func<IQueryable<long?>, double?>(Queryable.Average).Method, source, cancellationToken);

    public static Task<double?> AverageAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, long?>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, double?>(new Func<IQueryable<TSource>, Expression<Func<TSource, long?>>, double?>(Queryable.Average).Method, source, cancellationToken, Quote(selector));

    public static Task<double> SumAsync(this IQueryable<double> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<double, double>(new Func<IQueryable<double>, double>(Queryable.Sum).Method, source, cancellationToken);

    public static Task<double> SumAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, double>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, double>(new Func<IQueryable<TSource>, Expression<Func<TSource, double>>, double>(Queryable.Sum).Method, source, cancellationToken, Quote(selector));

    public static Task<double> AverageAsync(this IQueryable<double> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<double, double>(new Func<IQueryable<double>, double>(Queryable.Average).Method, source, cancellationToken);

    public static Task<double> AverageAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, double>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, double>(new Func<IQueryable<TSource>, Expression<Func<TSource, double>>, double>(Queryable.Average).Method, source, cancellationToken, Quote(selector));

    public static Task<double?> SumAsync(this IQueryable<double?> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<double?, double?>(new Func<IQueryable<double?>, double?>(Queryable.Sum).Method, source, cancellationToken);

    public static Task<double?> SumAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, double?>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, double?>(new Func<IQueryable<TSource>, Expression<Func<TSource, double?>>, double?>(Queryable.Sum).Method, source, cancellationToken, Quote(selector));

    public static Task<double?> AverageAsync(this IQueryable<double?> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<double?, double?>(new Func<IQueryable<double?>, double?>(Queryable.Average).Method, source, cancellationToken);

    public static Task<double?> AverageAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, double?>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, double?>(new Func<IQueryable<TSource>, Expression<Func<TSource, double?>>, double?>(Queryable.Average).Method, source, cancellationToken, Quote(selector));

    public static Task<float> SumAsync(this IQueryable<float> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<float, float>(new Func<IQueryable<float>, float>(Queryable.Sum).Method, source, cancellationToken);

    public static Task<float> SumAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, float>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, float>(new Func<IQueryable<TSource>, Expression<Func<TSource, float>>, float>(Queryable.Sum).Method, source, cancellationToken, Quote(selector));

    public static Task<float> AverageAsync(this IQueryable<float> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<float, float>(new Func<IQueryable<float>, float>(Queryable.Average).Method, source, cancellationToken);

    public static Task<float> AverageAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, float>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, float>(new Func<IQueryable<TSource>, Expression<Func<TSource, float>>, float>(Queryable.Average).Method, source, cancellationToken, Quote(selector));

    public static Task<float?> SumAsync(this IQueryable<float?> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<float?, float?>(new Func<IQueryable<float?>, float?>(Queryable.Sum).Method, source, cancellationToken);

    public static Task<float?> SumAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, float?>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, float?>(new Func<IQueryable<TSource>, Expression<Func<TSource, float?>>, float?>(Queryable.Sum).Method, source, cancellationToken, Quote(selector));

    public static Task<float?> AverageAsync(this IQueryable<float?> source, CancellationToken cancellationToken = default)
        => ExecuteAsync<float?, float?>(new Func<IQueryable<float?>, float?>(Queryable.Average).Method, source, cancellationToken);

    public static Task<float?> AverageAsync<TSource>(this IQueryable<TSource> source, Expression<Func<TSource, float?>> selector, CancellationToken cancellationToken = default)
        => ExecuteAsync<TSource, float?>(new Func<IQueryable<TSource>, Expression<Func<TSource, float?>>, float?>(Queryable.Average).Method, source, cancellationToken, Quote(selector));

    // ------------------------------------------------------------------ query modifiers

    /// <summary>Loads a related entity or collection with the results (REL-3).</summary>
    public static IIncludableQueryable<TEntity, TProperty> Include<TEntity, TProperty>(
        this IQueryable<TEntity> source,
        Expression<Func<TEntity, TProperty>> navigationPropertyPath)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(navigationPropertyPath);
        var method = new Func<IQueryable<TEntity>, Expression<Func<TEntity, TProperty>>, IIncludableQueryable<TEntity, TProperty>>(Include).Method;
        return new IncludableQueryable<TEntity, TProperty>(
            Provider(source).CreateQuery<TEntity>(Expression.Call(null, method, source.Expression, Expression.Quote(navigationPropertyPath))));
    }

    /// <summary>Loads related data given as a dotted navigation path, e.g. <c>"Lines.Product"</c> (REL-3).</summary>
    public static IQueryable<TEntity> Include<TEntity>(this IQueryable<TEntity> source, string navigationPropertyPath)
        where TEntity : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(navigationPropertyPath);
        var method = new Func<IQueryable<TEntity>, string, IQueryable<TEntity>>(Include).Method;
        return Provider(source).CreateQuery<TEntity>(Expression.Call(null, method, source.Expression, Expression.Constant(navigationPropertyPath)));
    }

    /// <summary>Continues an Include from a collection navigation.</summary>
    public static IIncludableQueryable<TEntity, TProperty> ThenInclude<TEntity, TPreviousProperty, TProperty>(
        this IIncludableQueryable<TEntity, IEnumerable<TPreviousProperty>> source,
        Expression<Func<TPreviousProperty, TProperty>> navigationPropertyPath)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(navigationPropertyPath);
        var method = new Func<IIncludableQueryable<TEntity, IEnumerable<TPreviousProperty>>, Expression<Func<TPreviousProperty, TProperty>>, IIncludableQueryable<TEntity, TProperty>>(ThenInclude).Method;
        return new IncludableQueryable<TEntity, TProperty>(
            Provider(source).CreateQuery<TEntity>(Expression.Call(null, method, source.Expression, Expression.Quote(navigationPropertyPath))));
    }

    /// <summary>Continues an Include from a reference navigation.</summary>
    public static IIncludableQueryable<TEntity, TProperty> ThenInclude<TEntity, TPreviousProperty, TProperty>(
        this IIncludableQueryable<TEntity, TPreviousProperty> source,
        Expression<Func<TPreviousProperty, TProperty>> navigationPropertyPath)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(navigationPropertyPath);
        var method = new Func<IIncludableQueryable<TEntity, TPreviousProperty>, Expression<Func<TPreviousProperty, TProperty>>, IIncludableQueryable<TEntity, TProperty>>(ThenInclude).Method;
        return new IncludableQueryable<TEntity, TProperty>(
            Provider(source).CreateQuery<TEntity>(Expression.Call(null, method, source.Expression, Expression.Quote(navigationPropertyPath))));
    }

    /// <summary>Loads included collections with one query per collection (REL-5).</summary>
    public static IQueryable<TEntity> AsSplitQuery<TEntity>(this IQueryable<TEntity> source)
        where TEntity : class
        => Modify(new Func<IQueryable<TEntity>, IQueryable<TEntity>>(AsSplitQuery).Method, source);

    /// <summary>Loads included collections with joins in a single query (the default, REL-5).</summary>
    public static IQueryable<TEntity> AsSingleQuery<TEntity>(this IQueryable<TEntity> source)
        where TEntity : class
        => Modify(new Func<IQueryable<TEntity>, IQueryable<TEntity>>(AsSingleQuery).Method, source);

    /// <summary>
    /// Does nothing and returns <paramref name="source"/>: EF Micro never tracks entities, so every query is a no-tracking
    /// query. Provided so code written for EF Core compiles unchanged. There is no <c>AsTracking</c>, because no query
    /// can track.
    /// </summary>
    public static IQueryable<TEntity> AsNoTracking<TEntity>(this IQueryable<TEntity> source)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(source);
        return source;
    }

    /// <summary>
    /// Disables all global query filters for this query (FLT-4). Applies to the whole query, like in EF Core: every
    /// entity type it reads, including subqueries, navigations and included collections, not only the type it is called
    /// on, and also when it is called inside a subquery or on one operand of <c>Concat</c>/<c>Union</c>. Mind this with
    /// tenant filters.
    /// </summary>
    public static IQueryable<TEntity> IgnoreQueryFilters<TEntity>(this IQueryable<TEntity> source)
        where TEntity : class
        => Modify(new Func<IQueryable<TEntity>, IQueryable<TEntity>>(IgnoreQueryFilters).Method, source);

    /// <summary>
    /// Disables the named global query filters for this query (FLT-4): for every entity type the query reads, wherever in
    /// the query it is called (see <see cref="IgnoreQueryFilters{TEntity}(IQueryable{TEntity})"/>). Each name must be the
    /// name of a filter of an entity type the query uses; otherwise running the query throws
    /// <see cref="InvalidOperationException"/> listing the filter names that are known.
    /// </summary>
    public static IQueryable<TEntity> IgnoreQueryFilters<TEntity>(this IQueryable<TEntity> source, IReadOnlyCollection<string> filterKeys)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(filterKeys);
        var method = new Func<IQueryable<TEntity>, IReadOnlyCollection<string>, IQueryable<TEntity>>(IgnoreQueryFilters).Method;
        return Provider(source).CreateQuery<TEntity>(
            Expression.Call(null, method, source.Expression, Expression.Constant(filterKeys.ToArray(), typeof(IReadOnlyCollection<string>))));
    }

    /// <summary>
    /// Adds a SQL comment with <paramref name="tag"/> to the statement (QRY-12). The text is not part of the query's plan:
    /// queries that differ only in their tags share one cached plan, and the comment is rendered per execution (A-2).
    /// </summary>
    public static IQueryable<T> TagWith<T>(this IQueryable<T> source, string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var method = new Func<IQueryable<T>, string, IQueryable<T>>(TagWith).Method;
        return Provider(source).CreateQuery<T>(Expression.Call(null, method, source.Expression, Expression.Constant(tag)));
    }

    /// <summary>
    /// Lets this query run code in its final <c>Select</c> on the client when the code has no SQL translation, such as a
    /// call to a C# method (QRY-8). The query loads the rows and everything the code reads, runs the code for each row and
    /// logs a warning. Without this call the query throws, unless the context's options allow client evaluation
    /// (<see cref="MicroContextOptionsBuilder.AllowClientEvaluation"/>), and the build reports the code as an error
    /// (EFM1012). It applies to the whole query, wherever in the query it is called; for the build check, call it in the
    /// same expression as the <c>Select</c>.
    /// </summary>
    public static IQueryable<T> AllowClientEvaluation<T>(this IQueryable<T> source)
        => Modify(new Func<IQueryable<T>, IQueryable<T>>(AllowClientEvaluation).Method, source);

    /// <summary>Returns the SQL the query would run, with parameter declarations (QRY-11).</summary>
    public static string ToQueryString(this IQueryable source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Provider is MicroQueryProvider provider
            ? provider.ToQueryString(source.Expression)
            : throw NotMicroQuery(source.ElementType);
    }

    // ------------------------------------------------------------------ set-based writes

    /// <summary>Deletes every row matching the query in one statement and returns the row count (WRT-5).</summary>
    public static Task<int> ExecuteDeleteAsync<TSource>(this IQueryable<TSource> source, CancellationToken cancellationToken = default)
        => Provider(source).ExecuteDeleteAsync(source.Expression, cancellationToken);

    /// <summary>Updates every row matching the query in one statement and returns the row count (WRT-5).</summary>
    public static Task<int> ExecuteUpdateAsync<TSource>(
        this IQueryable<TSource> source,
        Action<UpdateSettersBuilder<TSource>> setPropertyCalls,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(setPropertyCalls);
        var provider = Provider(source);
        var builder = new UpdateSettersBuilder<TSource>();
        setPropertyCalls(builder);
        if (builder.Setters.Count == 0)
        {
            throw new ArgumentException("EF Micro: ExecuteUpdateAsync needs at least one SetProperty call.", nameof(setPropertyCalls));
        }

        return provider.ExecuteUpdateAsync(source.Expression, builder.Setters, cancellationToken);
    }

    // ------------------------------------------------------------------ helpers

    private static MicroQueryProvider Provider<TSource>(IQueryable<TSource> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Provider as MicroQueryProvider ?? throw NotMicroQuery(typeof(TSource));
    }

    private static InvalidOperationException NotMicroQuery(Type elementType)
        => new($"EF Micro: the source 'IQueryable<{elementType.Name}>' does not come from a MicroContext. EF Micro operators only work on queries that start from a MicroSet<T>.");

    private static IQueryable<TEntity> Modify<TEntity>(MethodInfo method, IQueryable<TEntity> source)
        => Provider(source).CreateQuery<TEntity>(Expression.Call(null, method, source.Expression));

    private static Task<TResult> ExecuteAsync<TSource, TResult>(MethodInfo operatorMethod, IQueryable<TSource> source, CancellationToken cancellationToken)
    {
        var provider = Provider(source);
        return provider.ExecuteAsync<TResult>(Expression.Call(operatorMethod, source.Expression), cancellationToken);
    }

    private static Task<TResult> ExecuteAsync<TSource, TResult>(MethodInfo operatorMethod, IQueryable<TSource> source, CancellationToken cancellationToken, Expression argument)
    {
        var provider = Provider(source);
        return provider.ExecuteAsync<TResult>(Expression.Call(operatorMethod, source.Expression, argument), cancellationToken);
    }

    /// <summary>
    /// The <see cref="Queryable"/> operator methods per element type, looked up once (a delegate's <c>Method</c> is a
    /// reflection lookup). The delegates name the generic instantiation statically, so this stays NativeAOT-safe.
    /// </summary>
    private static class Operators<TSource>
    {
        public static MethodInfo? First;

        public static MethodInfo? FirstPredicate;

        public static MethodInfo? FirstOrDefault;

        public static MethodInfo? FirstOrDefaultPredicate;

        public static MethodInfo? Single;

        public static MethodInfo? SinglePredicate;

        public static MethodInfo? SingleOrDefault;

        public static MethodInfo? SingleOrDefaultPredicate;

        public static MethodInfo? Last;

        public static MethodInfo? LastPredicate;

        public static MethodInfo? LastOrDefault;

        public static MethodInfo? LastOrDefaultPredicate;

        public static MethodInfo? Any;

        public static MethodInfo? AnyPredicate;

        public static MethodInfo? AllPredicate;

        public static MethodInfo? Count;

        public static MethodInfo? CountPredicate;

        public static MethodInfo? LongCount;

        public static MethodInfo? LongCountPredicate;

        public static MethodInfo? Min;

        public static MethodInfo? Max;
    }

    private static UnaryExpression Quote(LambdaExpression lambda)
    {
        ArgumentNullException.ThrowIfNull(lambda);
        return Expression.Quote(lambda);
    }
}
