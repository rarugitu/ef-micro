using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// The root of a LINQ query over an entity type (<c>MicroSet&lt;T&gt;.Expression</c>). It holds only the CLR type,
/// so composing a query never touches the model or the context.
/// </summary>
internal sealed class EntityQueryRootExpression : Expression
{
    private EntityQueryRootExpression(Type entityType, Type queryableType)
    {
        EntityType = entityType;
        Type = queryableType;
    }

    public static EntityQueryRootExpression Create<TEntity>() => Holder<TEntity>.Instance;

    public Type EntityType { get; }

    public override Type Type { get; }

    public override ExpressionType NodeType => ExpressionType.Extension;

    public override bool CanReduce => false;

    protected override Expression VisitChildren(ExpressionVisitor visitor) => this;

    public override bool Equals(object? obj) => obj is EntityQueryRootExpression other && other.EntityType == EntityType;

    public override int GetHashCode() => EntityType.GetHashCode();

    public override string ToString() => $"MicroSet<{EntityType.Name}>";

    private static class Holder<TEntity>
    {
        public static readonly EntityQueryRootExpression Instance = new(typeof(TEntity), typeof(IQueryable<TEntity>));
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
