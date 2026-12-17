using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query;

namespace Rarugitu.EfMicro;

/// <summary>
/// The entry point for queries and writes of one entity type. A set is stateless: it holds only its context, and
/// every operation goes straight to the database (no change tracking).
/// </summary>
/// <remarks>
/// The set supports <c>await foreach</c> through a public <see cref="GetAsyncEnumerator"/> method but deliberately does
/// not implement <see cref="IAsyncEnumerable{T}"/>: .NET 10's <c>System.Linq.AsyncEnumerable</c> operators would make
/// every LINQ call on a set (<c>db.Products.Where(...)</c>) ambiguous. Use <c>AsAsyncEnumerable()</c> for the interface.
/// </remarks>
public sealed class MicroSet<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TEntity>
    : IQueryable<TEntity>, IOrderedQueryable<TEntity>
    where TEntity : class
{
    private readonly MicroContext _context;
    private EntityQueryRootExpression? _expression;

    // Keeps the operators expression trees look up by reflection available under NativeAOT (see ExpressionTreeSupport).
    [DynamicDependency(nameof(Internal.ExpressionTreeSupport.PreserveOperators), typeof(Internal.ExpressionTreeSupport))]
    internal MicroSet(MicroContext context) => _context = context;

    /// <inheritdoc />
    public Type ElementType => typeof(TEntity);

    /// <inheritdoc />
    public Expression Expression => _expression ??= EntityQueryRootExpression.Create<TEntity>(_context);

    /// <inheritdoc />
    public IQueryProvider Provider => _context.QueryProvider;

    /// <summary>Finds an entity by primary key, or returns <see langword="null"/>. Always queries the database.</summary>
    public ValueTask<TEntity?> FindAsync(params object?[]? keyValues)
    {
        // FindAsync(42, cancellationToken) binds here; honor a trailing token like EF Core users expect.
        if (keyValues is { Length: > 1 } && keyValues[^1] is CancellationToken token)
        {
            return FindAsync(keyValues[..^1], token);
        }

        return FindAsync(keyValues, CancellationToken.None);
    }

    /// <summary>Finds an entity by primary key, or returns <see langword="null"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="keyValues"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The number of values does not match the key, a value is <see langword="null"/>, or a value has the wrong type.
    /// </exception>
    public ValueTask<TEntity?> FindAsync(object?[]? keyValues, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keyValues);
        var entityType = _context.Model.GetEntityType(typeof(TEntity));
        var key = entityType.PrimaryKey
                  ?? throw new InvalidOperationException($"EF Micro: FindAsync cannot be used on '{entityType.DisplayName}' because it is keyless.");
        if (keyValues.Length != key.Properties.Count)
        {
            throw new ArgumentException(
                $"EF Micro: '{entityType.DisplayName}' has a key of {key.Properties.Count} part(s) ({string.Join(", ", key.Properties.Select(p => p.Name))}), but {keyValues?.Length ?? 0} value(s) were passed to FindAsync.",
                nameof(keyValues));
        }

        var parameter = Expression.Parameter(typeof(TEntity), "e");
        Expression? predicate = null;
        for (var i = 0; i < keyValues.Length; i++)
        {
            var property = key.Properties[i];
            var value = keyValues[i]
                        ?? throw new ArgumentException(
                            $"EF Micro: key value {i} for '{entityType.DisplayName}.{property.Name}' is null; FindAsync needs a value for every key part.",
                            nameof(keyValues));
            if (ModelFinalizerTypes.Unwrap(value.GetType()) != ModelFinalizerTypes.Unwrap(property.ClrType))
            {
                throw new ArgumentException(
                    $"EF Micro: key value {i} for '{entityType.DisplayName}.{property.Name}' has type '{value.GetType().Name}', but the property is '{property.ClrType.Name}'.",
                    nameof(keyValues));
            }

            var member = Expression.MakeMemberAccess(parameter, (System.Reflection.MemberInfo?)property.PropertyInfo ?? property.FieldInfo!);
            var constant = Expression.Convert(
                Expression.ArrayIndex(Expression.Constant(keyValues), Expression.Constant(i)),
                property.ClrType);
            var equal = Expression.Equal(member, constant);
            predicate = predicate is null ? equal : Expression.AndAlso(predicate, equal);
        }

        var query = this.Where(Expression.Lambda<Func<TEntity, bool>>(predicate!, parameter));
        return new ValueTask<TEntity?>(query.FirstOrDefaultAsync(cancellationToken));
    }

    /// <summary>Inserts the entity and copies generated values (identity, row version, defaults) back to it (WRT-1).</summary>
    public Task InsertAsync(TEntity entity, CancellationToken cancellationToken = default)
        => _context.Services.UpdatePipeline.InsertAsync(_context, entity, cancellationToken);

    /// <summary>Inserts several entities efficiently and atomically (WRT-2).</summary>
    public Task InsertRangeAsync(IEnumerable<TEntity> entities, CancellationToken cancellationToken = default)
        => _context.Services.UpdatePipeline.InsertRangeAsync(_context, entities, cancellationToken);

    /// <summary>Updates every column by key, checking the concurrency token (WRT-3).</summary>
    public Task UpdateAsync(TEntity entity, CancellationToken cancellationToken = default)
        => _context.Services.UpdatePipeline.UpdateAsync(_context, entity, cancellationToken);

    /// <summary>Updates only the listed properties, e.g. <c>o => new { o.Status, o.Total }</c> (WRT-9).</summary>
    public Task UpdateAsync<TProperties>(TEntity entity, Expression<Func<TEntity, TProperties>> properties, CancellationToken cancellationToken = default)
        => _context.Services.UpdatePipeline.UpdateAsync(_context, entity, properties, cancellationToken);

    /// <summary>Deletes the entity by key, checking the concurrency token (WRT-4).</summary>
    public Task DeleteAsync(TEntity entity, CancellationToken cancellationToken = default)
        => _context.Services.UpdatePipeline.DeleteAsync(_context, entity, cancellationToken);

    /// <inheritdoc />
    public IEnumerator<TEntity> GetEnumerator() => _context.QueryProvider.Enumerate<TEntity>(Expression).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Streams the entities of the set (<c>await foreach</c>).</summary>
    public IAsyncEnumerator<TEntity> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        => _context.QueryProvider.EnumerateAsync<TEntity>(Expression, cancellationToken).GetAsyncEnumerator(cancellationToken);

    /// <inheritdoc />
    public override string ToString() => $"MicroSet<{typeof(TEntity).Name}>";
}

file static class ModelFinalizerTypes
{
    public static Type Unwrap(Type type) => Nullable.GetUnderlyingType(type) ?? type;
}
