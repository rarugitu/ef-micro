using System.Collections;

namespace Rarugitu.EfMicro.NorthwindTests;

/// <summary>
/// EF Micro's query modifiers for the ported tests, which run each query on the in-memory expected data too. There EF
/// Core's operators do nothing, while EF Micro's throw. These call EF Micro's for its own queries and return any other
/// source unchanged. Calls inside a query's expression tree are replaced by EF Micro's (<see cref="EfPropertyRewriter"/>).
/// The compiler prefers them in the ported files because their namespace is nearer.
/// </summary>
public static class QueryOperators
{
    private static bool InMemory(IQueryable source) => source.Provider is EnumerableQuery;

    public static IIncludableQueryable<TEntity, TProperty> Include<TEntity, TProperty>(
        this IQueryable<TEntity> source, Expression<Func<TEntity, TProperty>> navigationPropertyPath)
        where TEntity : class
        => InMemory(source) ? new Unchanged<TEntity, TProperty>(source) : MicroQueryableExtensions.Include(source, navigationPropertyPath);

    public static IQueryable<TEntity> Include<TEntity>(this IQueryable<TEntity> source, string navigationPropertyPath)
        where TEntity : class
        => InMemory(source) ? source : MicroQueryableExtensions.Include(source, navigationPropertyPath);

    public static IIncludableQueryable<TEntity, TProperty> ThenInclude<TEntity, TPreviousProperty, TProperty>(
        this IIncludableQueryable<TEntity, IEnumerable<TPreviousProperty>> source, Expression<Func<TPreviousProperty, TProperty>> navigationPropertyPath)
        where TEntity : class
        => InMemory(source) ? new Unchanged<TEntity, TProperty>(source) : MicroQueryableExtensions.ThenInclude(source, navigationPropertyPath);

    public static IIncludableQueryable<TEntity, TProperty> ThenInclude<TEntity, TPreviousProperty, TProperty>(
        this IIncludableQueryable<TEntity, TPreviousProperty> source, Expression<Func<TPreviousProperty, TProperty>> navigationPropertyPath)
        where TEntity : class
        => InMemory(source) ? new Unchanged<TEntity, TProperty>(source) : MicroQueryableExtensions.ThenInclude(source, navigationPropertyPath);

    public static IQueryable<TEntity> AsSplitQuery<TEntity>(this IQueryable<TEntity> source)
        where TEntity : class
        => InMemory(source) ? source : MicroQueryableExtensions.AsSplitQuery(source);

    public static IQueryable<TEntity> IgnoreQueryFilters<TEntity>(this IQueryable<TEntity> source)
        where TEntity : class
        => InMemory(source) ? source : MicroQueryableExtensions.IgnoreQueryFilters(source);

    public static IQueryable<T> TagWith<T>(this IQueryable<T> source, string tag)
        => InMemory(source) ? source : MicroQueryableExtensions.TagWith(source, tag);

    /// <summary>EF Micro's method for one of the methods above.</summary>
    internal static MethodInfo ToMicro(MethodInfo method)
    {
        var parameters = method.GetParameters().Select(p => p.ParameterType).ToArray();
        return typeof(MicroQueryableExtensions).GetMethods()
            .Where(m => m.Name == method.Name && m.GetGenericArguments().Length == method.GetGenericArguments().Length)
            .Select(m => m.MakeGenericMethod(method.GetGenericArguments()))
            .Single(m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters));
    }

    private sealed class Unchanged<TEntity, TProperty>(IQueryable<TEntity> source) : IIncludableQueryable<TEntity, TProperty>
    {
        public Type ElementType => source.ElementType;

        public Expression Expression => source.Expression;

        public IQueryProvider Provider => source.Provider;

        public IEnumerator<TEntity> GetEnumerator() => source.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => source.GetEnumerator();
    }
}
