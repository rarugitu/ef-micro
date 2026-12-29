using System.Diagnostics.CodeAnalysis;

namespace Rarugitu.EfMicro.Query.Sql;

/// <summary>A column and the value written to it.</summary>
[Experimental("EFMICRO001")]
public sealed class ColumnValueSetter(ColumnExpression column, SqlExpression value)
{
    public ColumnExpression Column { get; } = column;

    public SqlExpression Value { get; } = value;
}

/// <summary>Base class of write commands. Their value is the number of affected rows.</summary>
[Experimental("EFMICRO001")]
public abstract class SqlCommandExpression() : SqlExpression(typeof(int), null)
{
    protected static IReadOnlyList<ColumnValueSetter> VisitSetters(SqlExpressionVisitor visitor, IReadOnlyList<ColumnValueSetter> setters, out bool changed)
    {
        changed = false;
        var result = new ColumnValueSetter[setters.Count];
        for (var i = 0; i < setters.Count; i++)
        {
            var column = (ColumnExpression)visitor.Visit(setters[i].Column);
            var value = visitor.Visit(setters[i].Value);
            changed |= !ReferenceEquals(column, setters[i].Column) || !ReferenceEquals(value, setters[i].Value);
            result[i] = new ColumnValueSetter(column, value);
        }

        return changed ? result : setters;
    }
}

/// <summary>
/// <c>INSERT INTO table (…) VALUES (…)</c> reading back <see cref="Returning"/> (WRT-1).
/// <see cref="HasTriggers"/> selects the trigger-safe read-back on SQL Server (WRT-7).
/// </summary>
[Experimental("EFMICRO001")]
public sealed class InsertCommand(TableExpression table, IReadOnlyList<ColumnValueSetter> values, IReadOnlyList<ColumnExpression> returning, bool hasTriggers = false)
    : SqlCommandExpression
{
    public TableExpression Table { get; } = table;

    public IReadOnlyList<ColumnValueSetter> Values { get; } = values;

    public IReadOnlyList<ColumnExpression> Returning { get; } = returning;

    public bool HasTriggers { get; } = hasTriggers;

    /// <summary>The primary key columns, by which a trigger-safe read-back finds the inserted row (WRT-7).</summary>
    public IReadOnlyList<ColumnExpression> KeyColumns { get; init; } = [];

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitInsert(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var values = VisitSetters(visitor, Values, out var changed);
        var returning = visitor.VisitList(Returning);
        return changed || !ReferenceEquals(returning, Returning) ? new InsertCommand(Table, values, returning, HasTriggers) { KeyColumns = KeyColumns } : this;
    }
}

/// <summary><c>UPDATE table SET … WHERE predicate</c> reading back <see cref="Returning"/> (WRT-3).</summary>
[Experimental("EFMICRO001")]
public sealed class UpdateCommand(TableExpression table, IReadOnlyList<ColumnValueSetter> setters, SqlExpression predicate, IReadOnlyList<ColumnExpression> returning, bool hasTriggers = false)
    : SqlCommandExpression
{
    public TableExpression Table { get; } = table;

    public IReadOnlyList<ColumnValueSetter> Setters { get; } = setters;

    public SqlExpression Predicate { get; } = predicate;

    public IReadOnlyList<ColumnExpression> Returning { get; } = returning;

    public bool HasTriggers { get; } = hasTriggers;

    /// <summary>The primary key columns with the key of the updated row, by which a trigger-safe read-back finds it (WRT-7).</summary>
    public IReadOnlyList<ColumnValueSetter> Key { get; init; } = [];

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitUpdate(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var setters = VisitSetters(visitor, Setters, out var changed);
        var predicate = visitor.Visit(Predicate);
        var returning = visitor.VisitList(Returning);
        return changed || !ReferenceEquals(predicate, Predicate) || !ReferenceEquals(returning, Returning)
            ? new UpdateCommand(Table, setters, predicate, returning, HasTriggers) { Key = Key }
            : this;
    }
}

/// <summary>
/// <c>DELETE FROM table WHERE predicate</c> (WRT-4). <see cref="HasTriggers"/> selects a trigger-safe row count on
/// SQL Server (WRT-7).
/// </summary>
[Experimental("EFMICRO001")]
public sealed class DeleteCommand(TableExpression table, SqlExpression predicate, bool hasTriggers = false) : SqlCommandExpression
{
    public TableExpression Table { get; } = table;

    public SqlExpression Predicate { get; } = predicate;

    public bool HasTriggers { get; } = hasTriggers;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitDelete(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var predicate = visitor.Visit(Predicate);
        return ReferenceEquals(predicate, Predicate) ? this : new DeleteCommand(Table, predicate, HasTriggers);
    }
}

/// <summary>ExecuteUpdate: updates <see cref="Target"/> rows selected by <see cref="Source"/> (WRT-5).</summary>
[Experimental("EFMICRO001")]
public sealed class UpdateFromQueryCommand(TableExpression target, SelectExpression source, IReadOnlyList<ColumnValueSetter> setters) : SqlCommandExpression
{
    public TableExpression Target { get; } = target;

    public SelectExpression Source { get; } = source;

    public IReadOnlyList<ColumnValueSetter> Setters { get; } = setters;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitUpdateFromQuery(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var source = (SelectExpression)visitor.Visit(Source);
        var setters = VisitSetters(visitor, Setters, out var changed);
        return changed || !ReferenceEquals(source, Source) ? new UpdateFromQueryCommand(Target, source, setters) : this;
    }
}

/// <summary>ExecuteDelete: deletes <see cref="Target"/> rows selected by <see cref="Source"/> (WRT-5).</summary>
[Experimental("EFMICRO001")]
public sealed class DeleteFromQueryCommand(TableExpression target, SelectExpression source) : SqlCommandExpression
{
    public TableExpression Target { get; } = target;

    public SelectExpression Source { get; } = source;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitDeleteFromQuery(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var source = (SelectExpression)visitor.Visit(Source);
        return ReferenceEquals(source, Source) ? this : new DeleteFromQueryCommand(Target, source);
    }
}
