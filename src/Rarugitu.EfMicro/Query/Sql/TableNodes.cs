using System.Diagnostics.CodeAnalysis;

namespace Rarugitu.EfMicro.Query.Sql;

/// <summary>A source in a FROM clause.</summary>
[Experimental("EFMICRO001")]
public abstract class TableExpressionBase(string? alias) : SqlExpression(typeof(object), null)
{
    /// <summary>The alias; <see langword="null"/> only for a top-level <see cref="SelectExpression"/>.</summary>
    public string? Alias { get; } = alias;
}

/// <summary>A table or view.</summary>
[Experimental("EFMICRO001")]
public sealed class TableExpression(string name, string? schema, string alias) : TableExpressionBase(alias)
{
    public string Name { get; } = name;

    public string? Schema { get; } = schema;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitTable(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor) => this;
}

[Experimental("EFMICRO001")]
public enum JoinType
{
    Inner,
    Left,
    Cross,

    /// <summary>SQL Server <c>CROSS APPLY</c> / PostgreSQL <c>JOIN LATERAL … ON TRUE</c>.</summary>
    CrossApply,

    /// <summary>SQL Server <c>OUTER APPLY</c> / PostgreSQL <c>LEFT JOIN LATERAL … ON TRUE</c>.</summary>
    OuterApply,

    /// <summary><c>RIGHT JOIN</c> (.NET 10 <c>RightJoin</c>).</summary>
    Right,
}

/// <summary>A joined table source. Its alias is the alias of <see cref="Table"/>.</summary>
[Experimental("EFMICRO001")]
public sealed class JoinExpression(JoinType joinType, TableExpressionBase table, SqlExpression? joinPredicate) : TableExpressionBase(table.Alias)
{
    public JoinType JoinType { get; } = joinType;

    public TableExpressionBase Table { get; } = table;

    /// <summary>The ON predicate; <see langword="null"/> for cross joins and applies.</summary>
    public SqlExpression? JoinPredicate { get; } = joinPredicate;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitJoin(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var table = (TableExpressionBase)visitor.Visit(Table);
        var predicate = visitor.Visit(JoinPredicate);
        return ReferenceEquals(table, Table) && ReferenceEquals(predicate, JoinPredicate) ? this : new JoinExpression(JoinType, table, predicate);
    }
}

[Experimental("EFMICRO001")]
public enum SetOperationType
{
    /// <summary><c>UNION</c> (distinct).</summary>
    Union,

    /// <summary><c>UNION ALL</c>.</summary>
    Concat,
    Intersect,
    Except,
}

/// <summary>A set operation over two selects, used as a table source.</summary>
[Experimental("EFMICRO001")]
public sealed class SetOperationExpression(SetOperationType operationType, SelectExpression source1, SelectExpression source2, string alias)
    : TableExpressionBase(alias)
{
    public SetOperationType OperationType { get; } = operationType;

    public SelectExpression Source1 { get; } = source1;

    public SelectExpression Source2 { get; } = source2;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitSetOperation(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var source1 = (SelectExpression)visitor.Visit(Source1);
        var source2 = (SelectExpression)visitor.Visit(Source2);
        return ReferenceEquals(source1, Source1) && ReferenceEquals(source2, Source2) ? this : new SetOperationExpression(OperationType, source1, source2, Alias!);
    }
}

/// <summary>
/// A SELECT statement. Immutable: the <c>With*</c> methods return modified copies, so translation builds the tree
/// step by step without sharing mutable state between cached plans.
/// </summary>
[Experimental("EFMICRO001")]
public sealed class SelectExpression : TableExpressionBase
{
    public SelectExpression(
        IReadOnlyList<ProjectionExpression> projections,
        IReadOnlyList<TableExpressionBase> tables,
        SqlExpression? predicate = null,
        IReadOnlyList<SqlExpression>? groupBy = null,
        SqlExpression? having = null,
        IReadOnlyList<OrderingExpression>? orderings = null,
        SqlExpression? offset = null,
        SqlExpression? limit = null,
        bool isDistinct = false,
        IReadOnlyList<string>? tags = null,
        string? alias = null)
        : base(alias)
    {
        Projections = projections;
        Tables = tables;
        Predicate = predicate;
        GroupBy = groupBy ?? [];
        Having = having;
        Orderings = orderings ?? [];
        Offset = offset;
        Limit = limit;
        IsDistinct = isDistinct;
        Tags = tags ?? [];
    }

    public IReadOnlyList<ProjectionExpression> Projections { get; }

    public IReadOnlyList<TableExpressionBase> Tables { get; }

    public SqlExpression? Predicate { get; }

    public IReadOnlyList<SqlExpression> GroupBy { get; }

    public SqlExpression? Having { get; }

    public IReadOnlyList<OrderingExpression> Orderings { get; }

    public SqlExpression? Offset { get; }

    public SqlExpression? Limit { get; }

    public bool IsDistinct { get; }

    /// <summary>Comments rendered before the statement (QRY-12).</summary>
    public IReadOnlyList<string> Tags { get; }

    public SelectExpression WithProjections(IReadOnlyList<ProjectionExpression> projections)
        => new(projections, Tables, Predicate, GroupBy, Having, Orderings, Offset, Limit, IsDistinct, Tags, Alias);

    public SelectExpression WithTables(IReadOnlyList<TableExpressionBase> tables)
        => new(Projections, tables, Predicate, GroupBy, Having, Orderings, Offset, Limit, IsDistinct, Tags, Alias);

    public SelectExpression WithPredicate(SqlExpression? predicate)
        => new(Projections, Tables, predicate, GroupBy, Having, Orderings, Offset, Limit, IsDistinct, Tags, Alias);

    public SelectExpression WithGroupBy(IReadOnlyList<SqlExpression> groupBy, SqlExpression? having)
        => new(Projections, Tables, Predicate, groupBy, having, Orderings, Offset, Limit, IsDistinct, Tags, Alias);

    public SelectExpression WithOrderings(IReadOnlyList<OrderingExpression> orderings)
        => new(Projections, Tables, Predicate, GroupBy, Having, orderings, Offset, Limit, IsDistinct, Tags, Alias);

    public SelectExpression WithOffset(SqlExpression? offset)
        => new(Projections, Tables, Predicate, GroupBy, Having, Orderings, offset, Limit, IsDistinct, Tags, Alias);

    public SelectExpression WithLimit(SqlExpression? limit)
        => new(Projections, Tables, Predicate, GroupBy, Having, Orderings, Offset, limit, IsDistinct, Tags, Alias);

    public SelectExpression WithDistinct(bool isDistinct)
        => new(Projections, Tables, Predicate, GroupBy, Having, Orderings, Offset, Limit, isDistinct, Tags, Alias);

    public SelectExpression WithTags(IReadOnlyList<string> tags)
        => new(Projections, Tables, Predicate, GroupBy, Having, Orderings, Offset, Limit, IsDistinct, tags, Alias);

    public SelectExpression WithAlias(string? alias)
        => new(Projections, Tables, Predicate, GroupBy, Having, Orderings, Offset, Limit, IsDistinct, Tags, alias);

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitSelect(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var projections = visitor.VisitList(Projections);
        var tables = visitor.VisitList(Tables);
        var predicate = visitor.Visit(Predicate);
        var groupBy = visitor.VisitList(GroupBy);
        var having = visitor.Visit(Having);
        var orderings = visitor.VisitList(Orderings);
        var offset = visitor.Visit(Offset);
        var limit = visitor.Visit(Limit);

        return ReferenceEquals(projections, Projections) && ReferenceEquals(tables, Tables) && ReferenceEquals(predicate, Predicate)
               && ReferenceEquals(groupBy, GroupBy) && ReferenceEquals(having, Having) && ReferenceEquals(orderings, Orderings)
               && ReferenceEquals(offset, Offset) && ReferenceEquals(limit, Limit)
            ? this
            : new SelectExpression(projections, tables, predicate, groupBy, having, orderings, offset, limit, IsDistinct, Tags, Alias);
    }
}
