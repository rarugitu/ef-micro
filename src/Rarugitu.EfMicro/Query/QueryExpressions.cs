using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// The root of a LINQ query over an entity type (<c>MicroSet&lt;T&gt;.Expression</c>). It holds the CLR type and the
/// context instance of the set, so composing a query never touches the model, and a query that combines sets of
/// different context instances is rejected (A-5). Equality ignores the context: cached expressions hold the
/// context-free <see cref="Unbound"/> root.
/// </summary>
internal sealed class EntityQueryRootExpression : Expression
{
    private readonly EntityQueryRootExpression? _unbound;

    private EntityQueryRootExpression(Type entityType, Type queryableType, MicroContext? context, EntityQueryRootExpression? unbound)
    {
        EntityType = entityType;
        Type = queryableType;
        Context = context;
        _unbound = unbound;
    }

    /// <summary>The root without a context, shared by all queries over <typeparamref name="TEntity"/>.</summary>
    public static EntityQueryRootExpression Create<TEntity>() => Holder<TEntity>.Instance;

    /// <summary>The root of the set of <typeparamref name="TEntity"/> of <paramref name="context"/>.</summary>
    public static EntityQueryRootExpression Create<TEntity>(MicroContext context)
        => new(typeof(TEntity), typeof(IQueryable<TEntity>), context, Holder<TEntity>.Instance);

    public Type EntityType { get; }

    /// <summary>The context instance whose set this root is, or <see langword="null"/> for the <see cref="Unbound"/> root.</summary>
    public MicroContext? Context { get; }

    /// <summary>The equal root without a context, for expressions that outlive the query (caches).</summary>
    public EntityQueryRootExpression Unbound => _unbound ?? this;

    public override Type Type { get; }

    public override ExpressionType NodeType => ExpressionType.Extension;

    public override bool CanReduce => false;

    protected override Expression VisitChildren(ExpressionVisitor visitor) => this;

    public override bool Equals(object? obj) => obj is EntityQueryRootExpression other && other.EntityType == EntityType;

    public override int GetHashCode() => EntityType.GetHashCode();

    public override string ToString() => $"MicroSet<{EntityType.Name}>";

    private static class Holder<TEntity>
    {
        public static readonly EntityQueryRootExpression Instance = new(typeof(TEntity), typeof(IQueryable<TEntity>), null, null);
    }
}

/// <summary>A query parameter produced by parameter extraction (QRY-9). Its value is supplied per execution.</summary>
internal sealed class QueryParameterExpression(string name, Type type) : Expression
{
    public string Name { get; } = name;

    public override Type Type { get; } = type;

    public override ExpressionType NodeType => ExpressionType.Extension;

    public override bool CanReduce => false;

    protected override Expression VisitChildren(ExpressionVisitor visitor) => this;

    public override bool Equals(object? obj) => obj is QueryParameterExpression other && other.Name == Name && other.Type == Type;

    public override int GetHashCode() => HashCode.Combine(Name, Type);

    public override string ToString() => "@" + Name;
}
