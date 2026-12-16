using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Sql;

/// <summary>
/// Base class of the immutable SQL syntax tree (ARCHITECTURE.md §6). Scalar nodes carry their CLR type and
/// <see cref="Storage.TypeMapping"/>; table, projection, ordering and command nodes have no mapping.
/// </summary>
[Experimental("EFMICRO001")]
public abstract class SqlExpression
{
    protected SqlExpression(Type type, TypeMapping? typeMapping)
    {
        ArgumentNullException.ThrowIfNull(type);
        Type = type;
        TypeMapping = typeMapping;
    }

    /// <summary>The CLR type of the value this node produces.</summary>
    public Type Type { get; }

    /// <summary>The store type mapping; <see langword="null"/> until inferred, and always for non-scalar nodes.</summary>
    public TypeMapping? TypeMapping { get; }

    /// <summary>Dispatches to the matching <c>Visit*</c> method of <paramref name="visitor"/>.</summary>
    protected internal abstract SqlExpression Accept(SqlExpressionVisitor visitor);

    /// <summary>Visits the children and returns this node, or a copy if a child changed.</summary>
    protected internal abstract SqlExpression VisitChildren(SqlExpressionVisitor visitor);

    public override string ToString() => SqlTreePrinter.Print(this);
}

/// <summary>Visits and optionally rewrites a SQL tree. The default implementations rebuild changed nodes.</summary>
[Experimental("EFMICRO001")]
public abstract class SqlExpressionVisitor
{
    [return: NotNullIfNotNull(nameof(node))]
    public virtual SqlExpression? Visit(SqlExpression? node) => node?.Accept(this);

    /// <summary>Visits the children of <paramref name="node"/> with this visitor (for visitors in other assemblies).</summary>
    protected SqlExpression VisitChildren(SqlExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitSelect(SelectExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitTable(TableExpression node) => node;

    protected internal virtual SqlExpression VisitJoin(JoinExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitSetOperation(SetOperationExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitColumn(ColumnExpression node) => node;

    protected internal virtual SqlExpression VisitParameter(SqlParameterExpression node) => node;

    protected internal virtual SqlExpression VisitConstant(SqlConstantExpression node) => node;

    protected internal virtual SqlExpression VisitFragment(SqlFragmentExpression node) => node;

    protected internal virtual SqlExpression VisitBinary(SqlBinaryExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitUnary(SqlUnaryExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitFunction(SqlFunctionExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitCase(CaseExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitIn(InExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitExists(ExistsExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitLike(LikeExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitScalarSubquery(ScalarSubqueryExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitTemplate(SqlTemplateExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitProjection(ProjectionExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitOrdering(OrderingExpression node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitInsert(InsertCommand node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitUpdate(UpdateCommand node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitDelete(DeleteCommand node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitUpdateFromQuery(UpdateFromQueryCommand node) => node.VisitChildren(this);

    protected internal virtual SqlExpression VisitDeleteFromQuery(DeleteFromQueryCommand node) => node.VisitChildren(this);

    /// <summary>Called for provider-specific nodes.</summary>
    protected internal virtual SqlExpression VisitExtension(SqlExpression node) => node.VisitChildren(this);

    /// <summary>Visits a list; returns the same instance when nothing changed.</summary>
    public IReadOnlyList<T> VisitList<T>(IReadOnlyList<T> nodes)
        where T : SqlExpression
    {
        T[]? changed = null;
        for (var i = 0; i < nodes.Count; i++)
        {
            var visited = (T)Visit(nodes[i]);
            if (!ReferenceEquals(visited, nodes[i]) && changed is null)
            {
                changed = new T[nodes.Count];
                for (var j = 0; j < i; j++)
                {
                    changed[j] = nodes[j];
                }
            }

            if (changed is not null)
            {
                changed[i] = visited;
            }
        }

        return changed ?? nodes;
    }
}
