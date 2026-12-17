using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Sql;

/// <summary>A column of a table source.</summary>
[Experimental("EFMICRO001")]
public sealed class ColumnExpression(string name, string tableAlias, Type type, TypeMapping? typeMapping, bool isNullable)
    : SqlExpression(type, typeMapping)
{
    public string Name { get; } = name;

    public string TableAlias { get; } = tableAlias;

    public bool IsNullable { get; } = isNullable;

    public ColumnExpression WithTableAlias(string alias) => new(Name, alias, Type, TypeMapping, IsNullable);

    public ColumnExpression WithNullability(bool nullable) => new(Name, TableAlias, Type, TypeMapping, nullable);

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitColumn(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor) => this;
}

/// <summary>A reference to a query parameter (its value is supplied per execution).</summary>
[Experimental("EFMICRO001")]
public sealed class SqlParameterExpression(string name, Type type, TypeMapping? typeMapping, bool isNullable = true)
    : SqlExpression(type, typeMapping)
{
    /// <summary>The parameter name without the provider prefix.</summary>
    public string Name { get; } = name;

    public bool IsNullable { get; } = isNullable;

    public SqlParameterExpression WithTypeMapping(TypeMapping? mapping) => new(Name, Type, mapping, IsNullable);

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitParameter(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor) => this;
}

/// <summary>
/// A constant value of the query (QRY-9). Constants of value types that could carry user data (strings, binary,
/// date/time, <see cref="Guid"/>, <see langword="decimal"/>) are sent as parameters when the plan is compiled (S-5); the
/// others (null, booleans, numbers, enums) are rendered as literals.
/// </summary>
[Experimental("EFMICRO001")]
public sealed class SqlConstantExpression(object? value, Type type, TypeMapping? typeMapping)
    : SqlExpression(type, typeMapping)
{
    public object? Value { get; } = value;

    /// <summary>
    /// A constant the translator itself adds (such as the 0 of <c>COALESCE(SUM(x), 0)</c>): always rendered as a literal,
    /// never sent as a parameter.
    /// </summary>
    internal bool IsInline { get; init; }

    public SqlConstantExpression WithTypeMapping(TypeMapping? mapping) => new(Value, Type, mapping) { IsInline = IsInline };

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitConstant(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor) => this;
}

/// <summary>Raw SQL text such as <c>*</c>. Never built from values.</summary>
[Experimental("EFMICRO001")]
public sealed class SqlFragmentExpression(string sql) : SqlExpression(typeof(object), null)
{
    public string Sql { get; } = sql;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitFragment(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor) => this;
}

[Experimental("EFMICRO001")]
public enum SqlBinaryOperator
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Modulo,
    BitwiseAnd,
    BitwiseOr,
    ExclusiveOr,
    AndAlso,
    OrElse,
    Equal,
    NotEqual,
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,
}

[Experimental("EFMICRO001")]
public sealed class SqlBinaryExpression(SqlBinaryOperator operatorType, SqlExpression left, SqlExpression right, Type type, TypeMapping? typeMapping)
    : SqlExpression(type, typeMapping)
{
    public SqlBinaryOperator OperatorType { get; } = operatorType;

    public SqlExpression Left { get; } = left;

    public SqlExpression Right { get; } = right;

    /// <summary>Whether this is a comparison or logical operator (produces a condition).</summary>
    public bool IsCondition => OperatorType is SqlBinaryOperator.AndAlso or SqlBinaryOperator.OrElse or SqlBinaryOperator.Equal or SqlBinaryOperator.NotEqual
        or SqlBinaryOperator.LessThan or SqlBinaryOperator.LessThanOrEqual or SqlBinaryOperator.GreaterThan or SqlBinaryOperator.GreaterThanOrEqual;

    public SqlBinaryExpression Update(SqlExpression left, SqlExpression right)
        => ReferenceEquals(left, Left) && ReferenceEquals(right, Right) ? this : new(OperatorType, left, right, Type, TypeMapping);

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitBinary(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor) => Update(visitor.Visit(Left), visitor.Visit(Right));
}

[Experimental("EFMICRO001")]
public enum SqlUnaryOperator
{
    Not,
    Negate,
    BitwiseNot,
    IsNull,
    IsNotNull,

    /// <summary>A cast to the node's <see cref="SqlExpression.TypeMapping"/> store type.</summary>
    Convert,
}

[Experimental("EFMICRO001")]
public sealed class SqlUnaryExpression(SqlUnaryOperator operatorType, SqlExpression operand, Type type, TypeMapping? typeMapping)
    : SqlExpression(type, typeMapping)
{
    public SqlUnaryOperator OperatorType { get; } = operatorType;

    public SqlExpression Operand { get; } = operand;

    public bool IsCondition => OperatorType is SqlUnaryOperator.IsNull or SqlUnaryOperator.IsNotNull
                               || (OperatorType == SqlUnaryOperator.Not && Type == typeof(bool));

    public SqlUnaryExpression Update(SqlExpression operand)
        => ReferenceEquals(operand, Operand) ? this : new(OperatorType, operand, Type, TypeMapping);

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitUnary(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor) => Update(visitor.Visit(Operand));
}

/// <summary>A function call. <see cref="Arguments"/> is <see langword="null"/> for niladic functions (no parentheses).</summary>
[Experimental("EFMICRO001")]
public sealed class SqlFunctionExpression(
    string name,
    IReadOnlyList<SqlExpression>? arguments,
    Type type,
    TypeMapping? typeMapping,
    string? schema = null,
    bool isBuiltIn = true,
    bool isNullable = true) : SqlExpression(type, typeMapping)
{
    public string Name { get; } = name;

    public string? Schema { get; } = schema;

    public IReadOnlyList<SqlExpression>? Arguments { get; } = arguments;

    public bool IsNiladic => Arguments is null;

    public bool IsBuiltIn { get; } = isBuiltIn;

    public bool IsNullable { get; } = isNullable;

    public SqlFunctionExpression Update(IReadOnlyList<SqlExpression>? arguments)
        => ReferenceEquals(arguments, Arguments) ? this : new(Name, arguments, Type, TypeMapping, Schema, IsBuiltIn, IsNullable);

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitFunction(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
        => Update(Arguments is null ? null : visitor.VisitList(Arguments));
}

[Experimental("EFMICRO001")]
public sealed class CaseWhenClause(SqlExpression test, SqlExpression result)
{
    public SqlExpression Test { get; } = test;

    public SqlExpression Result { get; } = result;
}

/// <summary><c>CASE [operand] WHEN … THEN … [ELSE …] END</c>.</summary>
[Experimental("EFMICRO001")]
public sealed class CaseExpression(SqlExpression? operand, IReadOnlyList<CaseWhenClause> whenClauses, SqlExpression? elseResult, Type type, TypeMapping? typeMapping)
    : SqlExpression(type, typeMapping)
{
    public SqlExpression? Operand { get; } = operand;

    public IReadOnlyList<CaseWhenClause> WhenClauses { get; } = whenClauses;

    public SqlExpression? ElseResult { get; } = elseResult;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitCase(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var operand = visitor.Visit(Operand);
        var changed = !ReferenceEquals(operand, Operand);
        var clauses = new List<CaseWhenClause>(WhenClauses.Count);
        foreach (var clause in WhenClauses)
        {
            var test = visitor.Visit(clause.Test);
            var result = visitor.Visit(clause.Result);
            changed |= !ReferenceEquals(test, clause.Test) || !ReferenceEquals(result, clause.Result);
            clauses.Add(new CaseWhenClause(test, result));
        }

        var elseResult = visitor.Visit(ElseResult);
        changed |= !ReferenceEquals(elseResult, ElseResult);
        return changed ? new CaseExpression(operand, clauses, elseResult, Type, TypeMapping) : this;
    }
}

/// <summary>
/// <c>item IN (…)</c> over a value list, a collection parameter (rendered per execution, QRY-9) or a subquery.
/// Negation is expressed with <see cref="SqlUnaryOperator.Not"/>.
/// </summary>
[Experimental("EFMICRO001")]
public sealed class InExpression : SqlExpression
{
    public InExpression(SqlExpression item, IReadOnlyList<SqlExpression>? values, SqlParameterExpression? valuesParameter, SelectExpression? subquery, TypeMapping? typeMapping)
        : this(item, values, valuesParameter, subquery, typeMapping, isNegated: false)
    {
    }

    /// <summary>
    /// Creates an <c>IN</c> or, when <paramref name="isNegated"/>, a <c>NOT IN</c>. A negated collection parameter is
    /// rendered with C# semantics per execution (nulls in the list and a nullable item are handled, QRY-7).
    /// </summary>
    public InExpression(SqlExpression item, IReadOnlyList<SqlExpression>? values, SqlParameterExpression? valuesParameter, SelectExpression? subquery, TypeMapping? typeMapping, bool isNegated)
        : base(typeof(bool), typeMapping)
    {
        if ((values is null ? 0 : 1) + (valuesParameter is null ? 0 : 1) + (subquery is null ? 0 : 1) != 1)
        {
            throw new ArgumentException("Exactly one of values, valuesParameter and subquery must be set.");
        }

        Item = item;
        Values = values;
        ValuesParameter = valuesParameter;
        Subquery = subquery;
        IsNegated = isNegated;
    }

    public SqlExpression Item { get; }

    /// <summary>Whether this is <c>NOT IN</c>.</summary>
    public bool IsNegated { get; }

    /// <summary>Returns the negation of this expression.</summary>
    public InExpression Negate() => new(Item, Values, ValuesParameter, Subquery, TypeMapping, !IsNegated);

    public IReadOnlyList<SqlExpression>? Values { get; }

    public SqlParameterExpression? ValuesParameter { get; }

    public SelectExpression? Subquery { get; }

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitIn(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var item = visitor.Visit(Item);
        var values = Values is null ? null : visitor.VisitList(Values);
        var parameter = (SqlParameterExpression?)visitor.Visit(ValuesParameter);
        var subquery = (SelectExpression?)visitor.Visit(Subquery);
        return ReferenceEquals(item, Item) && ReferenceEquals(values, Values) && ReferenceEquals(parameter, ValuesParameter) && ReferenceEquals(subquery, Subquery)
            ? this
            : new InExpression(item, values, parameter, subquery, TypeMapping, IsNegated);
    }
}

/// <summary><c>EXISTS (subquery)</c>.</summary>
[Experimental("EFMICRO001")]
public sealed class ExistsExpression(SelectExpression subquery, TypeMapping? typeMapping) : SqlExpression(typeof(bool), typeMapping)
{
    public SelectExpression Subquery { get; } = subquery;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitExists(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var subquery = (SelectExpression)visitor.Visit(Subquery);
        return ReferenceEquals(subquery, Subquery) ? this : new ExistsExpression(subquery, TypeMapping);
    }
}

/// <summary><c>match LIKE pattern [ESCAPE escape]</c>.</summary>
[Experimental("EFMICRO001")]
public sealed class LikeExpression(SqlExpression match, SqlExpression pattern, SqlExpression? escapeChar, TypeMapping? typeMapping)
    : SqlExpression(typeof(bool), typeMapping)
{
    public SqlExpression Match { get; } = match;

    public SqlExpression Pattern { get; } = pattern;

    public SqlExpression? EscapeChar { get; } = escapeChar;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitLike(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var match = visitor.Visit(Match);
        var pattern = visitor.Visit(Pattern);
        var escape = visitor.Visit(EscapeChar);
        return ReferenceEquals(match, Match) && ReferenceEquals(pattern, Pattern) && ReferenceEquals(escape, EscapeChar)
            ? this
            : new LikeExpression(match, pattern, escape, TypeMapping);
    }
}

/// <summary>A subquery returning one value.</summary>
[Experimental("EFMICRO001")]
public sealed class ScalarSubqueryExpression(SelectExpression subquery, Type type, TypeMapping? typeMapping) : SqlExpression(type, typeMapping)
{
    public SelectExpression Subquery { get; } = subquery;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitScalarSubquery(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var subquery = (SelectExpression)visitor.Visit(Subquery);
        return ReferenceEquals(subquery, Subquery) ? this : new ScalarSubqueryExpression(subquery, Type, TypeMapping);
    }
}

/// <summary>
/// Provider SQL written as a template with <c>{0}</c>, <c>{1}</c>… placeholders for its arguments, e.g.
/// <c>{0} AT TIME ZONE 'UTC'</c>. Templates are fixed strings authored by providers, never built from values.
/// </summary>
[Experimental("EFMICRO001")]
public sealed class SqlTemplateExpression(string template, IReadOnlyList<SqlExpression> arguments, Type type, TypeMapping? typeMapping, bool isNullable = true)
    : SqlExpression(type, typeMapping)
{
    public string Template { get; } = template;

    public IReadOnlyList<SqlExpression> Arguments { get; } = arguments;

    public bool IsNullable { get; } = isNullable;

    public SqlTemplateExpression Update(IReadOnlyList<SqlExpression> arguments)
        => ReferenceEquals(arguments, Arguments) ? this : new(Template, arguments, Type, TypeMapping, IsNullable);

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitTemplate(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor) => Update(visitor.VisitList(Arguments));
}

/// <summary>An item of a SELECT list.</summary>
[Experimental("EFMICRO001")]
public sealed class ProjectionExpression(SqlExpression expression, string alias) : SqlExpression(expression.Type, null)
{
    public SqlExpression Expression { get; } = expression;

    public string Alias { get; } = alias;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitProjection(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var expression = visitor.Visit(Expression);
        return ReferenceEquals(expression, Expression) ? this : new ProjectionExpression(expression, Alias);
    }
}

/// <summary>An item of an ORDER BY list.</summary>
[Experimental("EFMICRO001")]
public sealed class OrderingExpression(SqlExpression expression, bool isAscending) : SqlExpression(expression.Type, null)
{
    public SqlExpression Expression { get; } = expression;

    public bool IsAscending { get; } = isAscending;

    protected internal override SqlExpression Accept(SqlExpressionVisitor visitor) => visitor.VisitOrdering(this);

    protected internal override SqlExpression VisitChildren(SqlExpressionVisitor visitor)
    {
        var expression = visitor.Visit(Expression);
        return ReferenceEquals(expression, Expression) ? this : new OrderingExpression(expression, IsAscending);
    }
}
