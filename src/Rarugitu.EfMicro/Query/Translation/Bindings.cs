using System.Linq.Expressions;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Base class of the nodes that stand for SQL-backed values inside a projection (the C# expression describing each
/// result element). Lambda parameters are replaced by the current projection before a lambda body is translated, so
/// member accesses on these nodes resolve to columns, joins and subqueries.
/// </summary>
internal abstract class BindingExpression : Expression
{
    public sealed override ExpressionType NodeType => ExpressionType.Extension;

    public sealed override bool CanReduce => false;

    protected sealed override Expression VisitChildren(ExpressionVisitor visitor) => this;

    /// <summary>Never the BCL expression printer, which needs reflection metadata that NativeAOT trims (see <see cref="ExpressionPrinter"/>).</summary>
    public override string ToString() => GetType().Name;
}

/// <summary>A scalar SQL value of CLR type <see cref="Type"/>.</summary>
internal sealed class ScalarBinding(SqlExpression sql, Type type) : BindingExpression
{
    public SqlExpression Sql { get; } = sql;

    public override Type Type { get; } = type;

    public override string ToString() => Sql is ColumnExpression column ? $"{column.TableAlias}.{column.Name}" : Sql.ToString();
}

/// <summary>An entity read from columns of the query (a table, a join or a derived table).</summary>
internal sealed class EntityBinding : BindingExpression
{
    public EntityBinding(IEntityType entityType, IReadOnlyDictionary<IProperty, SqlExpression> columns, bool isNullable, ShapedQuery owner)
    {
        EntityType = entityType;
        Columns = columns;
        IsNullable = isNullable;
        Owner = owner;
    }

    public IEntityType EntityType { get; }

    /// <summary>Every column property (including complex type members) mapped to the SQL that reads it.</summary>
    public IReadOnlyDictionary<IProperty, SqlExpression> Columns { get; }

    /// <summary>Whether the entity may be absent (outer join); then all its columns are nullable.</summary>
    public bool IsNullable { get; }

    /// <summary>The query whose FROM clause holds the columns; navigation joins are added to it.</summary>
    public ShapedQuery Owner { get; }

    /// <summary>Reference navigations already joined for this binding.</summary>
    public Dictionary<INavigation, EntityBinding> JoinedReferences { get; init; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// For a joined reference: whether a filter was left out of the join because it was being translated (FLT-2). Such a
    /// join serves that filter only (<see cref="DropReferencesWithoutAllFilters"/>).
    /// </summary>
    public bool LacksFilters { get; set; }

    /// <summary>Navigations to load with the entity (REL-3).</summary>
    public IncludeNode Includes { get; init; } = new(null);

    public override Type Type => EntityType.ClrType;

    public SqlExpression Column(IProperty property) => Columns[property];

    public IEnumerable<SqlExpression> KeyColumns
        => EntityType.PrimaryKey?.Properties.Select(p => Columns[p]) ?? [];

    public EntityBinding WithColumns(IReadOnlyDictionary<IProperty, SqlExpression> columns, ShapedQuery owner, bool? isNullable = null)
        => new(EntityType, columns, isNullable ?? IsNullable, owner) { Includes = Includes };

    public EntityBinding WithOwner(ShapedQuery owner)
        => ReferenceEquals(owner, Owner) ? this : new(EntityType, Columns, IsNullable, owner) { Includes = Includes, JoinedReferences = JoinedReferences };

    /// <summary>
    /// Forgets the references joined without all their filters, so the query joins them again with the filters instead of
    /// reading rows that these hide.
    /// </summary>
    public void DropReferencesWithoutAllFilters()
    {
        foreach (var (navigation, joined) in JoinedReferences)
        {
            if (joined.LacksFilters)
            {
                JoinedReferences.Remove(navigation);
            }
            else
            {
                joined.DropReferencesWithoutAllFilters();
            }
        }
    }

    public override string ToString() => $"Entity<{EntityType.DisplayName}>";
}

/// <summary>A complex type value (VAL-1) read from columns of its owner's table.</summary>
internal sealed class ComplexBinding(IComplexProperty property, IReadOnlyDictionary<IProperty, SqlExpression> columns, bool isNullable, Type? type = null)
    : BindingExpression
{
    public IComplexProperty ComplexProperty { get; } = property;

    public IComplexType ComplexType => ComplexProperty.ComplexType;

    /// <summary>The columns of every (nested) member of the complex type.</summary>
    public IReadOnlyDictionary<IProperty, SqlExpression> Columns { get; } = columns;

    public bool IsNullable { get; } = isNullable;

    /// <summary>The property's type, or the struct itself for <c>.Value</c> of an optional struct (<c>b.Opt.Value</c>).</summary>
    public override Type Type { get; } = type ?? property.ClrType;
}

/// <summary>A collection navigation of an entity (<c>c.Orders</c>); a source for subqueries (REL-2).</summary>
internal sealed class CollectionNavigationBinding(EntityBinding parent, INavigation navigation) : BindingExpression
{
    public EntityBinding Parent { get; } = parent;

    public INavigation Navigation { get; } = navigation;

    public override Type Type => Navigation.ClrType;
}

/// <summary>The groups of a <c>GroupBy</c>: the key and the element projection, usable only through aggregates.</summary>
internal sealed class GroupingBinding(Expression key, Expression element, Type type) : BindingExpression
{
    public Expression Key { get; } = key;

    /// <summary>The projection of each element (over the source rows, before grouping).</summary>
    public Expression Element { get; } = element;

    /// <summary>The elements are entities and each is in the group once, so Distinct changes nothing.</summary>
    public bool HasDistinctElements { get; init; }

    /// <summary>
    /// A value of the grouped rows that is never NULL. Inside a subquery <c>COUNT(*)</c> counts the subquery's own rows;
    /// counting this value counts the group, as it names a column of the grouped query.
    /// </summary>
    public SqlExpression? RowMarker { get; init; }

    public override Type Type { get; } = type;
}

/// <summary>
/// The inner sequence of a <c>GroupJoin</c> for one outer element: the inner query and the key equality. It becomes a
/// join (<c>SelectMany</c>), a correlated subquery (aggregates) or a collection (projection).
/// </summary>
internal sealed class GroupJoinBinding(Expression innerQuery, LambdaExpression innerKeySelector, Expression outerKey, Type type) : BindingExpression
{
    public Expression InnerQuery { get; } = innerQuery;

    public LambdaExpression InnerKeySelector { get; } = innerKeySelector;

    /// <summary>The outer key, already bound to the outer projection.</summary>
    public Expression OuterKey { get; } = outerKey;

    public override Type Type { get; } = type;
}

/// <summary>A collection projected inside <c>Select</c> (QRY-3), loaded with the same query or a split query.</summary>
internal sealed class CollectionBinding(ShapedQuery inner, Type type, Type elementType, System.Reflection.MethodInfo? terminal) : BindingExpression
{
    public ShapedQuery Inner { get; } = inner;

    public override Type Type { get; } = type;

    public Type ElementType { get; } = elementType;

    /// <summary>A terminal operator applied to the list (e.g. <c>ToArray</c>), or <see langword="null"/>.</summary>
    public System.Reflection.MethodInfo? Terminal { get; } = terminal;

    public override string ToString() => $"Collection<{ElementType.Name}>";
}

/// <summary>A navigation to load with an entity (REL-3), with optional filter operators (REL-6) and children.</summary>
internal sealed class IncludeNode(INavigation? navigation)
{
    public INavigation? Navigation { get; } = navigation;

    public List<IncludeNode> Children { get; } = [];

    /// <summary>The filtered-Include operators (Where/OrderBy/ThenBy/Skip/Take), applied to the target query in order.</summary>
    public List<MethodCallExpression> Filters { get; } = [];

    /// <summary>A text form of <see cref="Filters"/>, to detect conflicting filters on the same navigation.</summary>
    public string? FilterKey { get; set; }

    public IncludeNode GetOrAdd(INavigation navigation)
    {
        foreach (var child in Children)
        {
            if (ReferenceEquals(child.Navigation, navigation))
            {
                return child;
            }
        }

        var node = new IncludeNode(navigation);
        Children.Add(node);
        return node;
    }

    public int CountCollections()
    {
        var count = 0;
        foreach (var child in Children)
        {
            count += (child.Navigation!.IsCollection ? 1 : 0) + child.CountCollections();
        }

        return count;
    }
}
