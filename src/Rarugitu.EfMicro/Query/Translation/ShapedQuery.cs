using System.Linq.Expressions;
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

    /// <summary>Exactly one row with one value (aggregates such as Count, Any).</summary>
    Scalar,
}

/// <summary>
/// A query being translated: the SQL tree so far, the projection (a C# expression over <see cref="BindingExpression"/>s
/// describing each result element), the identifier (the SQL values that identify a row, used to group the rows of
/// collection joins) and the cardinality.
/// </summary>
internal sealed class ShapedQuery(SelectExpression select, Expression projection)
{
    public SelectExpression Select { get; set; } = select;

    public Expression Projection { get; set; } = projection;

    /// <summary>The CLR type of each result element.</summary>
    public Type ElementType => Projection.Type;

    public ResultCardinality Cardinality { get; set; } = ResultCardinality.Enumerable;

    /// <summary>
    /// The SQL values identifying a row of this query (keys of its tables); <see langword="null"/> when rows cannot be
    /// identified (keyless entities), which only matters for collection projections and Include.
    /// </summary>
    public List<SqlExpression>? Identifier { get; set; } = [];

    /// <summary>For scalar results: a NULL result means "no rows" and must throw (Min/Max/Average over non-nullable values).</summary>
    public bool ThrowOnEmptyScalar { get; set; }

    /// <summary>The navigation the last Include/ThenInclude added, for a following ThenInclude.</summary>
    public IncludeNode? LastInclude { get; set; }

    /// <summary>The elements are groups (<c>GroupBy</c> before an aggregate projection).</summary>
    public bool IsGrouping => Projection is GroupingBinding;

    /// <summary>A copy that can be changed without affecting this query (the SQL tree is immutable).</summary>
    public ShapedQuery Clone()
    {
        var clone = new ShapedQuery(Select, Projection)
        {
            Cardinality = Cardinality,
            Identifier = Identifier is null ? null : [.. Identifier],
            ThrowOnEmptyScalar = ThrowOnEmptyScalar,
            LastInclude = LastInclude,
        };

        // A navigation bound on the copy joins its table to the copy.
        clone.Projection = QueryTranslator.CopyForOwner(Projection, clone);
        return clone;
    }

    /// <summary>Whether joins (navigations) can be added without changing the rows (no paging, DISTINCT or GROUP BY yet).</summary>
    public bool CanAddJoins
        => Select.Limit is null && Select.Offset is null && !Select.IsDistinct && Select.GroupBy.Count == 0
           && !Select.Tables.Any(t => t is SetOperationExpression);
}
