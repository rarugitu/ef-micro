using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.SqlServer.Query;

/// <summary>
/// SQL Server has no boolean values in expressions (ARCHITECTURE.md §6): a <c>bit</c> value used as a predicate becomes
/// <c>x = CAST(1 AS bit)</c>, and a predicate used as a value becomes
/// <c>CASE WHEN … THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END</c>.
/// </summary>
[Experimental("EFMICRO001")]
internal sealed class SearchConditionConverter(SqlExpressionFactory sql) : SqlExpressionVisitor
{
    private bool _isSearchCondition;

    private SqlExpression? Process(SqlExpression? expression, bool asCondition)
    {
        if (expression is null)
        {
            return null;
        }

        var parent = _isSearchCondition;
        _isSearchCondition = asCondition;
        try
        {
            return Visit(expression);
        }
        finally
        {
            _isSearchCondition = parent;
        }
    }

    protected override SqlExpression VisitSelect(SelectExpression node)
    {
        node = GuardFetch(node);
        var projections = node.Projections.Select(p => (ProjectionExpression)Process(p, false)!).ToList();
        var tables = node.Tables.Select(t => (TableExpressionBase)Process(t, false)!).ToList();
        var predicate = Process(node.Predicate, true);
        var groupBy = node.GroupBy.Select(g => Process(g, false)!).ToList();
        var having = Process(node.Having, true);
        var orderings = node.Orderings.Select(o => (OrderingExpression)Process(o, false)!).ToList();
        var offset = Process(node.Offset, false);
        var limit = Process(node.Limit, false);
        return node.WithProjections(projections)
            .WithTables(tables)
            .WithPredicate(predicate)
            .WithGroupBy(groupBy, having)
            .WithOrderings(orderings)
            .WithOffset(offset)
            .WithLimit(limit);
    }

    /// <summary>
    /// <c>FETCH NEXT n ROWS</c> fails for n = 0 ("must be greater than zero"), but <c>Take(0)</c> is an empty result. When
    /// the count is not a positive constant, the rows are filtered with <c>n &gt; 0</c> (in HAVING for groups, so the
    /// guard drops result rows) and FETCH gets <c>CASE WHEN n &gt; 0 THEN n ELSE 1 END</c>, which is always valid. The
    /// text does not depend on the value, so one plan serves every count. <c>TOP(0)</c> (no offset) is valid as is.
    /// </summary>
    private SelectExpression GuardFetch(SelectExpression node)
    {
        if (node.Offset is null || node.Limit is not { } limit || limit is SqlConstantExpression { Value: int and > 0 } or SqlConstantExpression { Value: long and > 0 })
        {
            return node;
        }

        object zeroValue = limit.Type == typeof(long) ? 0L : 0;
        object oneValue = limit.Type == typeof(long) ? 1L : 1;
        var zero = sql.Constant(zeroValue, limit.Type, limit.TypeMapping);
        var guard = sql.GreaterThan(limit, zero);
        var fetch = sql.Case([new CaseWhenClause(sql.GreaterThan(limit, zero), limit)], sql.Constant(oneValue, limit.Type, limit.TypeMapping));
        return node.GroupBy.Count > 0
            ? node.WithGroupBy(node.GroupBy, sql.AndAlsoOptional(node.Having, guard)).WithLimit(fetch)
            : node.WithPredicate(sql.AndAlsoOptional(node.Predicate, guard)).WithLimit(fetch);
    }

    protected override SqlExpression VisitJoin(JoinExpression node)
        => new JoinExpression(node.JoinType, (TableExpressionBase)Process(node.Table, false)!, Process(node.JoinPredicate, true));

    protected override SqlExpression VisitProjection(ProjectionExpression node)
    {
        _isSearchCondition = false;
        return base.VisitProjection(node);
    }

    protected override SqlExpression VisitOrdering(OrderingExpression node)
    {
        _isSearchCondition = false;
        return base.VisitOrdering(node);
    }

    protected override SqlExpression VisitBinary(SqlBinaryExpression node)
    {
        var context = _isSearchCondition;
        var logical = node.OperatorType is SqlBinaryOperator.AndAlso or SqlBinaryOperator.OrElse;
        var left = Process(node.Left, logical)!;
        var right = Process(node.Right, logical)!;
        var rebuilt = ReferenceEquals(left, node.Left) && ReferenceEquals(right, node.Right)
            ? node
            : new SqlBinaryExpression(node.OperatorType, left, right, node.Type, node.TypeMapping);
        return Apply(rebuilt, node.IsCondition, context);
    }

    protected override SqlExpression VisitUnary(SqlUnaryExpression node)
    {
        var context = _isSearchCondition;
        switch (node.OperatorType)
        {
            case SqlUnaryOperator.Not when IsBoolean(node.Type):
            {
                if (IsCondition(node.Operand))
                {
                    var operand = Process(node.Operand, true)!;
                    return Apply(new SqlUnaryExpression(SqlUnaryOperator.Not, operand, node.Type, node.TypeMapping), isCondition: true, context);
                }

                var value = Process(node.Operand, false)!;
                if (!context && node.Type == typeof(bool?))
                {
                    // A bool? value negated as a value (C#'s lifted !): ~x keeps NULL as NULL.
                    return new SqlUnaryExpression(SqlUnaryOperator.BitwiseNot, value, node.Type, node.TypeMapping);
                }

                // NOT on a bit value used as a condition: x = CAST(0 AS bit).
                var equalsFalse = new SqlBinaryExpression(SqlBinaryOperator.Equal, value, sql.Constant(false, typeof(bool), sql.BoolTypeMapping), typeof(bool), sql.BoolTypeMapping);
                return Apply(equalsFalse, isCondition: true, context);
            }

            case SqlUnaryOperator.IsNull or SqlUnaryOperator.IsNotNull:
            {
                var operand = Process(node.Operand, false)!;
                return Apply(new SqlUnaryExpression(node.OperatorType, operand, node.Type, node.TypeMapping), isCondition: true, context);
            }

            default:
            {
                var operand = Process(node.Operand, false)!;
                var rebuilt = ReferenceEquals(operand, node.Operand) ? node : new SqlUnaryExpression(node.OperatorType, operand, node.Type, node.TypeMapping);
                return Apply(rebuilt, isCondition: false, context);
            }
        }
    }

    protected override SqlExpression VisitCase(CaseExpression node)
    {
        var context = _isSearchCondition;
        var operand = Process(node.Operand, false);
        var clauses = node.WhenClauses
            .Select(c => new CaseWhenClause(Process(c.Test, operand is null)!, Process(c.Result, false)!))
            .ToList();
        var elseResult = Process(node.ElseResult, false);
        return Apply(new CaseExpression(operand, clauses, elseResult, node.Type, node.TypeMapping), isCondition: false, context);
    }

    protected override SqlExpression VisitColumn(ColumnExpression node) => Apply(node, false, _isSearchCondition);

    protected override SqlExpression VisitParameter(SqlParameterExpression node) => Apply(node, false, _isSearchCondition);

    protected override SqlExpression VisitConstant(SqlConstantExpression node) => Apply(node, false, _isSearchCondition);

    protected override SqlExpression VisitFunction(SqlFunctionExpression node) => Leaf(node, isCondition: false);

    protected override SqlExpression VisitScalarSubquery(ScalarSubqueryExpression node) => Leaf(node, isCondition: false);

    protected override SqlExpression VisitTemplate(SqlTemplateExpression node) => Leaf(node, isCondition: false);

    protected override SqlExpression VisitLike(LikeExpression node) => Leaf(node, isCondition: true);

    protected override SqlExpression VisitIn(InExpression node) => Leaf(node, isCondition: true);

    protected override SqlExpression VisitExists(ExistsExpression node) => Leaf(node, isCondition: true);

    /// <summary>Visits children as values, then adapts the node to the surrounding context.</summary>
    private SqlExpression Leaf(SqlExpression node, bool isCondition)
    {
        var context = _isSearchCondition;
        _isSearchCondition = false;
        var visited = VisitChildren(node);
        _isSearchCondition = context;
        return Apply(visited, isCondition, context);
    }

    private static bool IsCondition(SqlExpression expression)
        => expression switch
        {
            SqlBinaryExpression binary => binary.IsCondition,
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.Not } unary => IsBoolean(unary.Type),
            SqlUnaryExpression { OperatorType: SqlUnaryOperator.IsNull or SqlUnaryOperator.IsNotNull } => true,
            LikeExpression or InExpression or ExistsExpression => true,
            _ => false,
        };

    private static bool IsBoolean(Type type) => type == typeof(bool) || type == typeof(bool?);

    private SqlExpression Apply(SqlExpression expression, bool isCondition, bool searchCondition)
    {
        if (searchCondition && !isCondition && IsBoolean(expression.Type))
        {
            return new SqlBinaryExpression(
                SqlBinaryOperator.Equal, expression, sql.Constant(true, typeof(bool), sql.BoolTypeMapping), typeof(bool), sql.BoolTypeMapping);
        }

        if (!searchCondition && isCondition)
        {
            // A bool? predicate (C#'s lifted operators) keeps its NULL: CASE WHEN p THEN 1 WHEN NOT (p) THEN 0 END.
            if (expression.Type == typeof(bool?))
            {
                return new CaseExpression(
                    null,
                    [
                        new CaseWhenClause(expression, sql.Constant(true, typeof(bool), sql.BoolTypeMapping)),
                        new CaseWhenClause(new SqlUnaryExpression(SqlUnaryOperator.Not, expression, typeof(bool), sql.BoolTypeMapping), sql.Constant(false, typeof(bool), sql.BoolTypeMapping)),
                    ],
                    null,
                    typeof(bool?),
                    sql.BoolTypeMapping);
            }

            return new CaseExpression(
                null,
                [new CaseWhenClause(expression, sql.Constant(true, typeof(bool), sql.BoolTypeMapping))],
                sql.Constant(false, typeof(bool), sql.BoolTypeMapping),
                typeof(bool),
                sql.BoolTypeMapping);
        }

        return expression;
    }
}
