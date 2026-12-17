using System.Linq.Expressions;
using System.Reflection;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Translates a LINQ query into a <see cref="ShapedQuery"/> (ARCHITECTURE.md §6 step 4). Lambda parameters are replaced
/// by the current projection (<see cref="BindingExpression"/>s), so member accesses resolve structurally to columns,
/// navigation joins and subqueries. This file holds the sequence operators; scalar SQL translation, projections and
/// navigations live in the other parts of the class.
/// </summary>
internal sealed partial class QueryTranslator
{
    private readonly QueryCompilationContext _context;

    public QueryTranslator(QueryCompilationContext context) => _context = context;

    public QueryCompilationContext Context => _context;

    private SqlExpressionFactory Sql => _context.SqlFactory;

    /// <summary>Translates a top-level query.</summary>
    public ShapedQuery Translate(Expression query) => TranslateSequence(query);

    // ------------------------------------------------------------------ sequences

    /// <summary>Translates an expression producing a sequence (a query root, an operator chain, a navigation, …).</summary>
    public ShapedQuery TranslateSequence(Expression expression)
    {
        expression = Unquote(expression);
        switch (expression)
        {
            case EntityQueryRootExpression root:
                return CreateRoot(_context.Model.GetEntityType(root.EntityType));

            case MethodCallExpression call when IsSequenceOperator(call.Method):
                return TranslateOperator(call);

            case MethodCallExpression call when call.Method.DeclaringType == typeof(MicroQueryableExtensions):
                return TranslateMicroOperator(call);

            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } convert
                when convert.Type.IsAssignableFrom(convert.Operand.Type):
                return TranslateSequence(convert.Operand);
        }

        switch (Resolve(expression))
        {
            case CollectionNavigationBinding navigation:
                return CreateNavigationQuery(navigation.Parent, navigation.Navigation);
            case GroupJoinBinding groupJoin:
                return CreateGroupJoinQuery(groupJoin);
            case CollectionBinding { Terminal: null } collection:
                // A navigation or GroupJoin group carried through an intermediate projection (from x in group ...).
                return collection.Inner.Clone();
            case GroupingBinding:
                throw TranslationErrors.Untranslatable(
                    expression,
                    "the elements of a group can only be used through aggregates (Count, Sum, Min, Max, Average, Any).",
                    "Project aggregates, e.g. GroupBy(...).Select(g => new { g.Key, Count = g.Count() }).");
            case QueryParameterExpression or ConstantExpression or NewArrayExpression:
                throw TranslationErrors.Untranslatable(
                    expression,
                    "a local collection can only be used with Contains.",
                    "Use 'collection.Contains(x.Property)', which becomes IN (…).");
        }

        throw TranslationErrors.Untranslatable(expression, "it is not a query EF Micro can translate to SQL.");
    }

    private static bool IsSequenceOperator(MethodInfo method)
        => method.IsStatic && (method.DeclaringType == typeof(Queryable) || method.DeclaringType == typeof(Enumerable));

    private ShapedQuery TranslateOperator(MethodCallExpression call)
    {
        var name = call.Method.Name;
        switch (name)
        {
            case nameof(Queryable.AsQueryable) or nameof(Enumerable.AsEnumerable) or nameof(Enumerable.ToList) or nameof(Enumerable.ToArray)
                when call.Arguments.Count == 1:
                return TranslateSequence(call.Arguments[0]);
            case nameof(Queryable.Cast) or nameof(Queryable.OfType):
            {
                var inner = TranslateSequence(call.Arguments[0]);
                var target = call.Method.GetGenericArguments()[0];
                if (target != inner.ElementType)
                {
                    throw TranslationErrors.Untranslatable(call, $"'{name}' to a different type is not supported.");
                }

                return inner;
            }
        }

        var source = TranslateSequence(call.Arguments[0]);
        if (source.Cardinality != ResultCardinality.Enumerable)
        {
            throw TranslationErrors.Untranslatable(call, $"'{name}' cannot follow a single-result operator.");
        }

        if (source.IsGrouping && name is not (nameof(Queryable.Where) or nameof(Queryable.Select) or nameof(Queryable.OrderBy)
                or nameof(Queryable.OrderByDescending) or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending)
                or nameof(Queryable.Count) or nameof(Queryable.LongCount) or nameof(Queryable.Any) or nameof(Queryable.Skip) or nameof(Queryable.Take)))
        {
            throw TranslationErrors.Untranslatable(
                call,
                $"'{name}' cannot be applied to the groups of GroupBy.",
                "Follow GroupBy with Select(g => new { g.Key, ... aggregates ... }).");
        }

        switch (name)
        {
            case nameof(Queryable.Where) when IsLambda(call, 1, 1):
                return TranslateWhere(source, GetLambda(call, 1));

            case nameof(Queryable.Select) when IsLambda(call, 1, 1):
                return TranslateSelect(source, GetLambda(call, 1));

            case nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) when call.Arguments.Count == 2:
                return TranslateOrderBy(source, GetLambda(call, 1), ascending: name == nameof(Queryable.OrderBy), thenBy: false);

            case nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending) when call.Arguments.Count == 2:
                return TranslateOrderBy(source, GetLambda(call, 1), ascending: name == nameof(Queryable.ThenBy), thenBy: true);

            case nameof(Queryable.Reverse):
                return TranslateReverse(source, call);

            case nameof(Queryable.Skip) when call.Arguments[1].Type == typeof(int):
                return TranslateSkip(source, call.Arguments[1]);

            case nameof(Queryable.Take) when call.Arguments[1].Type == typeof(int):
                return TranslateTake(source, call.Arguments[1]);

            case nameof(Queryable.Distinct) when call.Arguments.Count == 1:
                return TranslateDistinct(source, call);

            case nameof(Queryable.First) or nameof(Queryable.FirstOrDefault) or nameof(Queryable.Single) or nameof(Queryable.SingleOrDefault)
                or nameof(Queryable.Last) or nameof(Queryable.LastOrDefault)
                when call.Arguments.Count == 1 || IsLambda(call, 1, 1):
                return TranslateSingleResult(source, call);

            case nameof(Queryable.ElementAt) or nameof(Queryable.ElementAtOrDefault) when call.Arguments[1].Type == typeof(int):
                source = TranslateSkip(source, call.Arguments[1]);
                return SetSingleResult(source, call, name == nameof(Queryable.ElementAt) ? ResultCardinality.First : ResultCardinality.FirstOrDefault, 1);

            case nameof(Queryable.Any) when call.Arguments.Count == 1 || IsLambda(call, 1, 1):
                return TranslateAny(source, call);

            case nameof(Queryable.All) when IsLambda(call, 1, 1):
                return TranslateAll(source, GetLambda(call, 1));

            case nameof(Queryable.Count) or nameof(Queryable.LongCount) when call.Arguments.Count == 1 || IsLambda(call, 1, 1):
                return TranslateCount(source, call);

            case nameof(Queryable.Sum) or nameof(Queryable.Min) or nameof(Queryable.Max) or nameof(Queryable.Average)
                when call.Arguments.Count == 1 || IsLambda(call, 1, 1):
                return TranslateAggregate(source, call);

            case nameof(Queryable.Contains) when call.Arguments.Count == 2:
                return TranslateContainsOperator(source, call);

            case nameof(Queryable.Join) when call.Arguments.Count == 5:
                return TranslateJoin(source, call, JoinType.Inner);

            case "LeftJoin" when call.Arguments.Count == 5:
                return TranslateJoin(source, call, JoinType.Left);

            case "RightJoin" when call.Arguments.Count == 5:
                return TranslateJoin(source, call, JoinType.Right);

            case nameof(Queryable.GroupJoin) when call.Arguments.Count == 5:
                return TranslateGroupJoin(source, call);

            case nameof(Queryable.SelectMany) when IsLambda(call, 1, 1) && (call.Arguments.Count == 2 || IsLambda(call, 2, 2)):
                return TranslateSelectMany(source, call);

            case nameof(Queryable.GroupBy) when IsLambda(call, 1, 1) && call.Arguments.Count <= 4 && call.Arguments.Skip(2).All(a => Unquote(a) is LambdaExpression):
                return TranslateGroupBy(source, call);

            case nameof(Queryable.Union) or nameof(Queryable.Concat) or nameof(Queryable.Intersect) or nameof(Queryable.Except)
                when call.Arguments.Count == 2:
                return TranslateSetOperation(source, call);

            case nameof(Queryable.DefaultIfEmpty):
                throw TranslationErrors.Untranslatable(
                    call,
                    "DefaultIfEmpty is only supported inside SelectMany, as a left join.",
                    "Use LeftJoin(...) or 'from x in group.DefaultIfEmpty()' after a GroupJoin.");
        }

        throw TranslationErrors.Untranslatable(
            call,
            $"the LINQ operator '{name}' is not supported by EF Micro in this form.",
            "Supported operators are listed in the documentation (QRY-2, QRY-3); evaluate the rest on the client after ToListAsync().");
    }

    private ShapedQuery TranslateMicroOperator(MethodCallExpression call)
        => call.Method.Name switch
        {
            nameof(MicroQueryableExtensions.Include) => TranslateInclude(call),
            nameof(MicroQueryableExtensions.ThenInclude) => TranslateInclude(call),
            _ => throw TranslationErrors.Untranslatable(call, $"'{call.Method.Name}' must be applied to the query, not inside it."),
        };

    // ------------------------------------------------------------------ filtering, projection, ordering, paging

    private ShapedQuery TranslateWhere(ShapedQuery source, LambdaExpression predicate)
    {
        if (source.IsGrouping)
        {
            var having = TranslatePredicate(Bind(predicate, source.Projection));
            source.Select = source.Select.WithGroupBy(source.Select.GroupBy, Sql.AndAlsoOptional(source.Select.Having, having));
            return source;
        }

        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct || source.Select.GroupBy.Count > 0)
        {
            source = Pushdown(source);
        }

        var sql = TranslatePredicate(Bind(predicate, source.Projection));
        if (sql is SqlConstantExpression { Value: true })
        {
            return source;
        }

        source.Select = source.Select.WithPredicate(Sql.AndAlsoOptional(source.Select.Predicate, sql));
        return source;
    }

    private ShapedQuery TranslateSelect(ShapedQuery source, LambdaExpression selector)
    {
        if (selector.Body == selector.Parameters[0])
        {
            return source;
        }

        if (source.Select.IsDistinct)
        {
            // DISTINCT applies to the projected values: a new projection must not change which rows are distinct.
            source = Pushdown(source);
        }
        else if (!source.CanAddJoins && !source.IsGrouping && UsesFilteredRequiredReference(selector.Body))
        {
            // A required navigation to a filtered entity is an INNER JOIN that drops rows (Q-8): after Skip/Take or a
            // set operation it applies to the result rows, so the page is taken first (as Join does, Q-1).
            source = Pushdown(source);
        }

        source.Projection = TranslateProjection(Bind(selector, source.Projection));
        if (source.Projection is GroupingBinding && !source.IsGrouping)
        {
            throw TranslationErrors.Untranslatable(selector, "a group cannot be projected.");
        }

        return source;
    }

    private ShapedQuery TranslateOrderBy(ShapedQuery source, LambdaExpression keySelector, bool ascending, bool thenBy)
    {
        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct)
        {
            source = Pushdown(source);
            if (!thenBy)
            {
                source.Select = source.Select.WithOrderings([]);
            }
        }

        var orderings = new List<OrderingExpression>();
        foreach (var key in FlattenKey(TranslateProjection(Bind(keySelector, source.Projection)), keySelector))
        {
            if (IsEnumStoredAsText(key))
            {
                throw TranslationErrors.Untranslatable(
                    keySelector,
                    "the enum is stored as text, so the database would order by the names alphabetically, not by the enum values.",
                    "Store the enum as a number, or order by an expression that maps each value to its rank.");
            }

            orderings.Add(new OrderingExpression(key, ascending));
        }

        source.Select = source.Select.WithOrderings(thenBy ? [.. source.Select.Orderings, .. orderings] : orderings);
        return source;
    }

    private ShapedQuery TranslateReverse(ShapedQuery source, Expression call)
    {
        if (source.Select.Orderings.Count == 0)
        {
            throw TranslationErrors.Untranslatable(call, "Reverse needs an ordering.", "Call OrderBy before Reverse.");
        }

        if (source.Select.Limit is not null || source.Select.Offset is not null)
        {
            source = Pushdown(source);
        }

        source.Select = source.Select.WithOrderings(source.Select.Orderings.Select(o => new OrderingExpression(o.Expression, !o.IsAscending)).ToArray());
        return source;
    }

    private ShapedQuery TranslateSkip(ShapedQuery source, Expression count)
    {
        if (source.Select.Limit is not null || source.Select.Offset is not null)
        {
            source = Pushdown(source);
        }

        source.Select = source.Select.WithOffset(Sql.ApplyDefaultTypeMapping(TranslateSql(count)));
        return source;
    }

    private ShapedQuery TranslateTake(ShapedQuery source, Expression count)
    {
        if (source.Select.Limit is not null)
        {
            source = Pushdown(source);
        }

        source.Select = source.Select.WithLimit(Sql.ApplyDefaultTypeMapping(TranslateSql(count)));
        return source;
    }

    private ShapedQuery TranslateDistinct(ShapedQuery source, Expression call)
    {
        if (source.Select.Limit is not null || source.Select.Offset is not null)
        {
            source = Pushdown(source);
        }

        var identifier = new List<SqlExpression>();
        foreach (var (sql, _) in Flatten(source.Projection, call, forDistinct: true))
        {
            identifier.Add(sql);
        }

        source.Select = source.Select.WithDistinct(true).WithOrderings([]);
        source.Identifier = identifier;
        return source;
    }

    private ShapedQuery TranslateSingleResult(ShapedQuery source, MethodCallExpression call)
    {
        var name = call.Method.Name;
        var last = name is nameof(Queryable.Last) or nameof(Queryable.LastOrDefault);
        if (last)
        {
            if (source.Select.Orderings.Count == 0)
            {
                throw TranslationErrors.Untranslatable(call, $"'{name}' needs an ordering to know which element is last.", "Call OrderBy before Last, or use First with a descending order.");
            }

            if (source.Select.Limit is not null || source.Select.Offset is not null)
            {
                source = Pushdown(source);
            }

            source.Select = source.Select.WithOrderings(source.Select.Orderings.Select(o => new OrderingExpression(o.Expression, !o.IsAscending)).ToArray());
        }

        if (call.Arguments.Count == 2)
        {
            source = TranslateWhere(source, GetLambda(call, 1));
        }

        var single = name is nameof(Queryable.Single) or nameof(Queryable.SingleOrDefault);
        var cardinality = name switch
        {
            nameof(Queryable.First) or nameof(Queryable.Last) => ResultCardinality.First,
            nameof(Queryable.FirstOrDefault) or nameof(Queryable.LastOrDefault) => ResultCardinality.FirstOrDefault,
            nameof(Queryable.Single) => ResultCardinality.Single,
            _ => ResultCardinality.SingleOrDefault,
        };
        return SetSingleResult(source, call, cardinality, single ? 2 : 1);
    }

    private ShapedQuery SetSingleResult(ShapedQuery source, Expression call, ResultCardinality cardinality, int limit)
    {
        if (source.IsGrouping)
        {
            throw TranslationErrors.Untranslatable(call, "a single group cannot be returned.", "Project aggregates with Select first.");
        }

        if (source.Select.Limit is not null)
        {
            source = Pushdown(source);
        }

        source.Select = source.Select.WithLimit(Sql.Constant(limit, typeof(int)));
        source.Cardinality = cardinality;
        return source;
    }

    // ------------------------------------------------------------------ scalar results

    private ShapedQuery ScalarResult(SqlExpression sql, Type type, SelectExpression? select = null)
        => new(select ?? new SelectExpression([], []), new ScalarBinding(sql, type)) { Cardinality = ResultCardinality.Scalar, Identifier = null };

    private ShapedQuery TranslateAny(ShapedQuery source, MethodCallExpression call)
    {
        if (call.Arguments.Count == 2)
        {
            source = TranslateWhere(source, GetLambda(call, 1));
        }

        return ScalarResult(Sql.Exists(AsExistsSubquery(source)), typeof(bool));
    }

    private ShapedQuery TranslateAll(ShapedQuery source, LambdaExpression predicate)
    {
        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct || source.Select.GroupBy.Count > 0)
        {
            source = Pushdown(source);
        }

        var sql = TranslatePredicate(Bind(predicate, source.Projection));
        source.Select = source.Select.WithPredicate(Sql.AndAlsoOptional(source.Select.Predicate, Negate(sql)));
        return ScalarResult(Sql.Not(Sql.Exists(AsExistsSubquery(source))), typeof(bool));
    }

    private static SelectExpression AsExistsSubquery(ShapedQuery source)
    {
        var select = source.Select;
        if (select.Limit is null && select.Offset is null)
        {
            select = select.WithOrderings([]);
        }

        return select.WithProjections([]).WithAlias(null).WithTags([]);
    }

    private ShapedQuery TranslateCount(ShapedQuery source, MethodCallExpression call)
    {
        if (call.Arguments.Count == 2)
        {
            source = TranslateWhere(source, GetLambda(call, 1));
        }

        if (source.IsGrouping)
        {
            source.Projection = ((GroupingBinding)source.Projection).Key;
        }

        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct || source.Select.GroupBy.Count > 0)
        {
            source = Pushdown(source);
        }

        var isLong = call.Method.Name == nameof(Queryable.LongCount);
        var count = Sql.Count(isLong);
        return ScalarResult(count, count.Type, source.Select.WithOrderings([]).WithProjections([]));
    }

    private ShapedQuery TranslateAggregate(ShapedQuery source, MethodCallExpression call)
    {
        if (call.Arguments.Count == 2)
        {
            source = TranslateSelect(source, GetLambda(call, 1));
        }

        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct
            || (source.Select.GroupBy.Count > 0 && !source.IsGrouping))
        {
            source = Pushdown(source);
        }

        if (source.Projection is not ScalarBinding scalar)
        {
            throw TranslationErrors.Untranslatable(call, $"'{call.Method.Name}' needs a scalar value to aggregate.", "Select the value to aggregate, e.g. Sum(o => o.Total).");
        }

        // SQL Server cannot aggregate a subquery (Msg 130): compute it in a derived table first.
        if (!_context.Provider.SupportsSubqueriesInAggregates && SubqueryFinder.Contains(scalar.Sql))
        {
            source = Pushdown(source);
            scalar = (ScalarBinding)source.Projection;
        }

        var (sql, throwOnEmpty) = CreateAggregate(call.Method.Name, scalar.Sql, call.Type, call);
        var result = ScalarResult(sql, call.Type, source.Select.WithOrderings([]).WithProjections([]));
        result.ThrowOnEmptyScalar = throwOnEmpty;
        return result;
    }

    /// <summary>Creates SUM/MIN/MAX/AVG with EF's semantics: Sum of nothing is 0; Min/Max/Average of nothing throws unless nullable.</summary>
    private (SqlExpression Sql, bool ThrowOnEmpty) CreateAggregate(string name, SqlExpression operand, Type resultType, Expression origin)
    {
        operand = Sql.ApplyDefaultTypeMapping(operand);
        if (operand.TypeMapping?.Converter is not null && name != nameof(Queryable.Min) && name != nameof(Queryable.Max))
        {
            throw TranslationErrors.Untranslatable(origin, $"'{name}' cannot aggregate a value-converted property.");
        }

        var operandType = Nullable.GetUnderlyingType(operand.Type) ?? operand.Type;
        if (name is nameof(Queryable.Min) or nameof(Queryable.Max) && (operandType == typeof(Guid) || operandType == typeof(byte[])))
        {
            throw TranslationErrors.Untranslatable(
                origin,
                $"'{name}' of '{operandType.Name}' values cannot be translated: the databases do not order them as .NET does (or at all).");
        }

        if (!_context.Provider.SupportsSubqueriesInAggregates && SubqueryFinder.Contains(operand))
        {
            throw TranslationErrors.Untranslatable(
                origin,
                $"the database cannot apply '{name}' to a value computed by a subquery here.",
                "Aggregate the rows of the query instead of the groups (Select the value, then aggregate), or aggregate on the client (AsEnumerable()).");
        }

        if (IsEnumStoredAsText(operand))
        {
            throw TranslationErrors.Untranslatable(
                origin,
                $"the enum is stored as text, so '{name}' would compare the names alphabetically, not the enum values.",
                "Store the enum as a number.");
        }

        var nullableResult = !resultType.IsValueType || Nullable.GetUnderlyingType(resultType) is not null;
        return name switch
        {
            nameof(Queryable.Sum) => (Sql.Sum(operand, resultType), false),
            nameof(Queryable.Average) => (Sql.Average(operand, resultType), !nullableResult),
            _ => (Sql.MinMax(name == nameof(Queryable.Min) ? "MIN" : "MAX", operand, resultType), !nullableResult),
        };
    }

    private ShapedQuery TranslateContainsOperator(ShapedQuery source, MethodCallExpression call)
    {
        var item = call.Arguments[1];
        if (source.Projection is EntityBinding)
        {
            throw TranslationErrors.Untranslatable(call, "Contains on an entity query is not supported.", "Compare keys instead: query.Any(e => e.Id == item.Id).");
        }

        var sql = TranslateContainsSubquery(source, TranslateSql(item), call);
        return ScalarResult(sql, typeof(bool));
    }

    // ------------------------------------------------------------------ joins

    private ShapedQuery TranslateJoin(ShapedQuery outer, MethodCallExpression call, JoinType joinType)
    {
        var inner = TranslateSequence(call.Arguments[1]);
        var outerKeySelector = GetLambda(call, 2);
        var innerKeySelector = GetLambda(call, 3);
        var resultSelector = GetLambda(call, 4);

        // A join applies to the outer query's result rows: after paging, DISTINCT, GROUP BY or a set operation those
        // rows only exist as a derived table (Q-1). RIGHT JOIN keeps every inner row, so it also needs the outer
        // query's filters and joins inside the derived table.
        if (!outer.CanAddJoins || (joinType == JoinType.Right && (outer.Select.Predicate is not null || outer.Select.Tables.Count > 1)))
        {
            outer = Pushdown(outer);
        }

        var outerKey = TranslateProjection(Bind(outerKeySelector, outer.Projection));
        var innerProjection = AddJoin(outer, inner, joinType, innerProjectionBound =>
        {
            var innerKey = TranslateProjection(Bind(innerKeySelector, innerProjectionBound));
            return JoinKeyPredicate(outerKey, innerKey, call);
        });

        var outerProjection = joinType == JoinType.Right ? MakeNullable(outer.Projection) : outer.Projection;
        outer.Projection = TranslateProjection(Bind(resultSelector, outerProjection, innerProjection));
        return outer;
    }

    /// <summary>
    /// Adds <paramref name="inner"/> to <paramref name="outer"/>'s FROM clause as a join and returns the inner projection
    /// rebound to it. A single plain table joins directly; anything else joins as a derived table.
    /// </summary>
    private Expression AddJoin(ShapedQuery outer, ShapedQuery inner, JoinType joinType, Func<Expression, SqlExpression?> predicateFactory)
    {
        TableExpressionBase table;
        Expression innerProjection;
        SqlExpression? innerPredicate = null;
        var simple = inner.Select.Tables.Count == 1 && inner.Select.Tables[0] is TableExpression && inner.Select.Predicate is null
                     && inner.Select.Limit is null && inner.Select.Offset is null && !inner.Select.IsDistinct && inner.Select.GroupBy.Count == 0
                     && !HasCollections(inner.Projection);
        if (simple)
        {
            table = inner.Select.Tables[0];
            innerProjection = ReplaceOwner(inner.Projection, outer);
        }
        else
        {
            var pushed = Pushdown(inner, keepOrderings: false);
            table = pushed.Select.Tables[0];
            innerProjection = ReplaceOwner(pushed.Projection, outer);
            inner = pushed;
        }

        var predicate = predicateFactory(innerProjection);
        predicate = Sql.AndAlsoOptional(predicate, innerPredicate);
        var nullable = joinType is JoinType.Left or JoinType.OuterApply;
        if (nullable)
        {
            innerProjection = MakeNullable(innerProjection);
        }

        if (joinType == JoinType.Right)
        {
            outer.Projection = MakeNullable(outer.Projection);
        }

        var actualJoinType = joinType == JoinType.Inner && predicate is null ? JoinType.Cross : joinType;
        outer.Select = outer.Select.WithTables([.. outer.Select.Tables, new JoinExpression(actualJoinType, table, predicate)]);
        outer.Identifier = outer.Identifier is null || inner.Identifier is null ? null : [.. outer.Identifier, .. inner.Identifier];
        return innerProjection;
    }

    private SqlExpression? JoinKeyPredicate(Expression outerKey, Expression innerKey, Expression origin)
    {
        var outerParts = Flatten(outerKey, origin).Select(p => p.Sql).ToList();
        var innerParts = Flatten(innerKey, origin).Select(p => p.Sql).ToList();
        if (outerParts.Count != innerParts.Count)
        {
            throw TranslationErrors.Untranslatable(origin, "the join keys do not have the same shape.");
        }

        SqlExpression? predicate = null;
        for (var i = 0; i < outerParts.Count; i++)
        {
            predicate = Sql.AndAlsoOptional(predicate, Sql.Equal(outerParts[i], innerParts[i]));
        }

        return predicate;
    }

    private ShapedQuery TranslateGroupJoin(ShapedQuery outer, MethodCallExpression call)
    {
        var outerKeySelector = GetLambda(call, 2);
        var innerKeySelector = GetLambda(call, 3);
        var resultSelector = GetLambda(call, 4);
        var outerKey = TranslateProjection(Bind(outerKeySelector, outer.Projection));
        var group = new GroupJoinBinding(call.Arguments[1], innerKeySelector, outerKey, resultSelector.Parameters[1].Type);
        outer.Projection = TranslateProjection(Bind(resultSelector, outer.Projection, group));
        return outer;
    }

    /// <summary>The inner sequence of a GroupJoin for the current outer row: the inner query filtered by the key.</summary>
    private ShapedQuery CreateGroupJoinQuery(GroupJoinBinding group)
    {
        var inner = TranslateSequence(group.InnerQuery);
        if (inner.Select.Limit is not null || inner.Select.Offset is not null || inner.Select.IsDistinct || inner.Select.GroupBy.Count > 0)
        {
            inner = Pushdown(inner);
        }

        var innerKey = TranslateProjection(Bind(group.InnerKeySelector, inner.Projection));
        var predicate = JoinKeyPredicate(group.OuterKey, innerKey, group.InnerKeySelector);
        inner.Select = inner.Select.WithPredicate(Sql.AndAlsoOptional(inner.Select.Predicate, predicate));
        return inner;
    }

    private ShapedQuery TranslateSelectMany(ShapedQuery outer, MethodCallExpression call)
    {
        if (!outer.CanAddJoins)
        {
            // The inner rows are joined to the outer query's result rows (Q-1), see TranslateJoin.
            outer = Pushdown(outer);
        }

        var collectionSelector = GetLambda(call, 1);
        var body = Bind(collectionSelector, outer.Projection);
        var defaultIfEmpty = false;
        if (Unquote(body) is MethodCallExpression { Method.Name: nameof(Enumerable.DefaultIfEmpty), Arguments.Count: 1 } die && IsSequenceOperator(die.Method))
        {
            defaultIfEmpty = true;
            body = die.Arguments[0];
        }

        var inner = TranslateSequence(body);
        if (inner.Cardinality != ResultCardinality.Enumerable)
        {
            throw TranslationErrors.Untranslatable(call, "the collection selector of SelectMany must return a sequence.");
        }

        Expression innerProjection;
        var simple = inner.Select.Tables.Count == 1 && inner.Select.Tables[0] is TableExpression
                     && inner.Select.Limit is null && inner.Select.Offset is null && !inner.Select.IsDistinct && inner.Select.GroupBy.Count == 0;
        if (simple)
        {
            // The inner predicate (correlation, filters, Where) becomes the join condition.
            var predicate = inner.Select.Predicate;
            var joinType = defaultIfEmpty ? JoinType.Left : predicate is null ? JoinType.Cross : JoinType.Inner;
            outer.Select = outer.Select.WithTables([.. outer.Select.Tables, new JoinExpression(joinType, inner.Select.Tables[0], predicate)]);
            innerProjection = ReplaceOwner(inner.Projection, outer);
        }
        else
        {
            var pushed = Pushdown(inner, keepOrderings: false);
            var joinType = defaultIfEmpty ? JoinType.OuterApply : JoinType.CrossApply;
            outer.Select = outer.Select.WithTables([.. outer.Select.Tables, new JoinExpression(joinType, pushed.Select.Tables[0], null)]);
            innerProjection = ReplaceOwner(pushed.Projection, outer);
            inner = pushed;
        }

        if (defaultIfEmpty)
        {
            innerProjection = MakeNullable(innerProjection);
        }

        outer.Identifier = outer.Identifier is null || inner.Identifier is null ? null : [.. outer.Identifier, .. inner.Identifier];
        outer.Projection = call.Arguments.Count == 3
            ? TranslateProjection(Bind(GetLambda(call, 2), outer.Projection, innerProjection))
            : innerProjection;
        return outer;
    }

    // ------------------------------------------------------------------ grouping

    private ShapedQuery TranslateGroupBy(ShapedQuery source, MethodCallExpression call)
    {
        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct || source.Select.GroupBy.Count > 0)
        {
            source = Pushdown(source);
        }

        var keySelector = GetLambda(call, 1);
        var key = TranslateProjection(Bind(keySelector, source.Projection));
        var groupBy = new List<SqlExpression>();
        foreach (var (sql, _) in Flatten(key, keySelector))
        {
            if (sql is SqlConstantExpression or SqlParameterExpression)
            {
                continue;
            }

            if (!_context.Provider.SupportsSubqueriesInAggregates && SubqueryFinder.Contains(sql))
            {
                throw TranslationErrors.Untranslatable(
                    keySelector,
                    "the database cannot group by a value computed by a subquery.",
                    "Group by columns, or group on the client (AsEnumerable()).");
            }

            groupBy.Add(sql);
        }

        if (groupBy.Count == 0)
        {
            // A key made only of constants or captured values (GroupBy(o => 1)) still makes no group for no rows, but an
            // aggregate without GROUP BY returns a row (Q-9). A constant can't be grouped by (SQL Server rejects it,
            // PostgreSQL reads an integer as a column position), so, as EF Core does, a derived table projects the key's
            // values and the query groups by those columns.
            var parts = Flatten(key, keySelector, forDistinct: true).Select(p => Sql.ApplyDefaultTypeMapping(p.Sql)).ToList();
            var projectKey = parts.Count > 0 && parts.All(p => p.TypeMapping is not null);
            source = PushdownWith(source, projectKey ? parts : [Sql.ApplyDefaultTypeMapping(Sql.Constant(1))], out var columns);
            key = projectKey ? RemapFlattened(key, columns, source) : TranslateProjection(Bind(keySelector, source.Projection));
            groupBy.AddRange(columns);
        }

        LambdaExpression? elementSelector = null;
        LambdaExpression? resultSelector = null;
        for (var i = 2; i < call.Arguments.Count; i++)
        {
            var lambda = GetLambda(call, i);
            if (lambda.Parameters.Count == 1)
            {
                elementSelector = lambda;
            }
            else
            {
                resultSelector = lambda;
            }
        }

        var element = elementSelector is null ? source.Projection : TranslateProjection(Bind(elementSelector, source.Projection));
        source.Select = source.Select.WithGroupBy(groupBy, null).WithOrderings([]);
        source.Identifier = groupBy;

        if (resultSelector is not null)
        {
            var group = new GroupingBinding(key, element, resultSelector.Parameters[1].Type);
            source.Projection = group;
            source.Projection = TranslateProjection(Bind(resultSelector, key, group));
            return source;
        }

        var groupingType = call.Type.GetGenericArguments()[0];
        source.Projection = new GroupingBinding(key, element, groupingType);
        return source;
    }

    /// <summary>
    /// <see cref="Pushdown"/> that also projects <paramref name="values"/> from the derived table and returns their
    /// columns (in the same order).
    /// </summary>
    private ShapedQuery PushdownWith(ShapedQuery query, IReadOnlyList<SqlExpression> values, out List<SqlExpression> columns)
    {
        // Pushdown remaps the identifier: the values ride along at its end.
        var identifier = query.Identifier;
        query.Identifier = [.. identifier ?? [], .. values];
        var pushed = Pushdown(query);
        var remapped = pushed.Identifier!;
        columns = remapped[^values.Count..];
        pushed.Identifier = identifier is null ? null : remapped[..^values.Count];
        return pushed;
    }

    // ------------------------------------------------------------------ set operations

    private ShapedQuery TranslateSetOperation(ShapedQuery source1, MethodCallExpression call)
    {
        var source2 = TranslateSequence(call.Arguments[1]);
        var type = call.Method.Name switch
        {
            nameof(Queryable.Union) => SetOperationType.Union,
            nameof(Queryable.Concat) => SetOperationType.Concat,
            nameof(Queryable.Intersect) => SetOperationType.Intersect,
            _ => SetOperationType.Except,
        };

        var operand1 = PrepareSetOperand(source1);
        var operand2 = PrepareSetOperand(source2);
        var parts1 = Flatten(operand1.Projection, call, forDistinct: true);
        var parts2 = Flatten(operand2.Projection, call, forDistinct: true);
        if (parts1.Count != parts2.Count)
        {
            throw TranslationErrors.Untranslatable(call, "both sides of a set operation must project the same shape.");
        }

        var alias = _context.CreateTableAlias(operand1.Select.Tables.Count > 0 && operand1.Select.Tables[0].Alias is { } a ? a : "u");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var projections1 = new List<ProjectionExpression>(parts1.Count);
        var projections2 = new List<ProjectionExpression>(parts1.Count);
        var columns = new List<SqlExpression>(parts1.Count);
        for (var i = 0; i < parts1.Count; i++)
        {
            var name = UniqueName(names, parts1[i].Name);
            var left = parts1[i].Sql;
            var right = parts2[i].Sql;
            var mapping = left.TypeMapping ?? right.TypeMapping;
            left = Sql.ApplyTypeMapping(left, mapping)!;
            right = Sql.ApplyTypeMapping(right, mapping)!;
            left = Sql.ApplyDefaultTypeMapping(left);
            right = Sql.ApplyDefaultTypeMapping(right);
            projections1.Add(new ProjectionExpression(left, name));
            projections2.Add(new ProjectionExpression(right, name));
            columns.Add(new ColumnExpression(name, alias, left.Type, left.TypeMapping, SqlNullability.IsNullable(left) || SqlNullability.IsNullable(right)));
        }

        var setOperation = new SetOperationExpression(
            type,
            operand1.Select.WithProjections(projections1),
            operand2.Select.WithProjections(projections2),
            alias);
        var result = new ShapedQuery(new SelectExpression([], [setOperation]), operand1.Projection);
        result.Projection = RemapFlattened(operand1.Projection, columns, result);
        result.Identifier = type == SetOperationType.Concat ? null : columns;
        return result;
    }

    private ShapedQuery PrepareSetOperand(ShapedQuery operand)
    {
        if (operand.Cardinality != ResultCardinality.Enumerable || operand.IsGrouping)
        {
            throw new InvalidOperationException("EF Micro: set operations need two sequences.");
        }

        if (operand.Select.Limit is not null || operand.Select.Offset is not null)
        {
            operand = Pushdown(operand, keepOrderings: false);
        }

        operand.Select = operand.Select.WithOrderings([]);
        return operand;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Replaces a lambda's parameters by the given projections and returns its body.</summary>
    internal static Expression Bind(LambdaExpression lambda, params Expression[] values)
        => new ParameterReplacer(lambda.Parameters, values).Visit(lambda.Body)!;

    internal static bool IsLambda(MethodCallExpression call, int index, int parameterCount)
        => call.Arguments.Count > index && Unquote(call.Arguments[index]) is LambdaExpression lambda && lambda.Parameters.Count == parameterCount;

    internal static LambdaExpression GetLambda(MethodCallExpression call, int index) => (LambdaExpression)Unquote(call.Arguments[index]);

    internal static Expression Unquote(Expression expression)
        => expression is UnaryExpression { NodeType: ExpressionType.Quote } quote ? quote.Operand : expression;

    private static string UniqueName(HashSet<string> names, string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            name = "c";
        }

        var candidate = name;
        var counter = 0;
        while (!names.Add(candidate))
        {
            candidate = name + counter++.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return candidate;
    }

    private sealed class ParameterReplacer(IReadOnlyList<ParameterExpression> parameters, IReadOnlyList<Expression> values) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
        {
            for (var i = 0; i < parameters.Count; i++)
            {
                if (parameters[i] == node)
                {
                    return values[i];
                }
            }

            return node;
        }

        protected override Expression VisitExtension(Expression node) => node;
    }
}

/// <summary>Finds subqueries (scalar subqueries, EXISTS, IN (SELECT …)) in a SQL value.</summary>
internal sealed class SubqueryFinder : SqlExpressionVisitor
{
    private bool _found;

    public static bool Contains(SqlExpression expression)
    {
        var finder = new SubqueryFinder();
        finder.Visit(expression);
        return finder._found;
    }

    protected internal override SqlExpression VisitSelect(SelectExpression node)
    {
        _found = true;
        return node;
    }
}
