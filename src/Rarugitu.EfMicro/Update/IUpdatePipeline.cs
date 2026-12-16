using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Update;

/// <summary>
/// Entity writes behind <c>MicroSet&lt;T&gt;</c> (WRT-*, CON-*). Owned by the Update area; implemented by
/// <see cref="UpdatePipeline"/>.
/// </summary>
internal interface IUpdatePipeline
{
    /// <summary>Inserts one entity and reads back store-generated values (WRT-1).</summary>
    Task InsertAsync<TEntity>(MicroContext context, TEntity entity, CancellationToken cancellationToken)
        where TEntity : class;

    /// <summary>Inserts several entities in batches, atomically (WRT-2).</summary>
    Task InsertRangeAsync<TEntity>(MicroContext context, IEnumerable<TEntity> entities, CancellationToken cancellationToken)
        where TEntity : class;

    /// <summary>Updates all columns by key, checking the concurrency token (WRT-3, CON-*).</summary>
    Task UpdateAsync<TEntity>(MicroContext context, TEntity entity, CancellationToken cancellationToken)
        where TEntity : class;

    /// <summary>Updates only the listed properties (WRT-9).</summary>
    Task UpdateAsync<TEntity>(MicroContext context, TEntity entity, LambdaExpression properties, CancellationToken cancellationToken)
        where TEntity : class;

    /// <summary>Deletes by key, checking the concurrency token (WRT-4).</summary>
    Task DeleteAsync<TEntity>(MicroContext context, TEntity entity, CancellationToken cancellationToken)
        where TEntity : class;
}
