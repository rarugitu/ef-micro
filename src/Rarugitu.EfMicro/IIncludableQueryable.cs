namespace Rarugitu.EfMicro;

/// <summary>A query with an <c>Include</c>, continued by <c>ThenInclude</c> (REL-3).</summary>
public interface IIncludableQueryable<out TEntity, out TProperty> : IQueryable<TEntity>;
