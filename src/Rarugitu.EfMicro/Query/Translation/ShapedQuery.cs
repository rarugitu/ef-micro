using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>How many results a query produces and what happens when there are none or several.</summary>
internal enum ResultCardinality
{
    /// <summary>A sequence (ToList, enumeration).</summary>
    Enumerable,
    First,
    FirstOrDefault,
    Single,
    SingleOrDefault,

    /// <summary>Exactly one row with one value (aggregates such as Count).</summary>
    Scalar,
}

/// <summary>What a query's rows represent; the projection is applied when translation finishes.</summary>
internal abstract class QueryProjection;

/// <summary>Rows are instances of an entity type read from <see cref="TableAlias"/>.</summary>
internal sealed class EntityProjection(IEntityType entityType, string tableAlias) : QueryProjection
{
    public IEntityType EntityType { get; } = entityType;

    public string TableAlias { get; } = tableAlias;
}

/// <summary>Rows hold a single scalar value.</summary>
internal sealed class ScalarProjection(SqlExpression expression) : QueryProjection
{
    public SqlExpression Expression { get; } = expression;
}

/// <summary>A query being translated: the SQL tree so far, what rows represent, and the cardinality.</summary>
internal sealed class ShapedQuery(SelectExpression select, QueryProjection projection, Type elementType)
{
    public SelectExpression Select { get; set; } = select;

    public QueryProjection Projection { get; set; } = projection;

    /// <summary>The CLR type of each result element.</summary>
    public Type ElementType { get; set; } = elementType;

    public ResultCardinality Cardinality { get; set; } = ResultCardinality.Enumerable;
}
