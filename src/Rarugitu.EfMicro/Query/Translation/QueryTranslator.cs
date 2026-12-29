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

    /// <summary>The query whose rows the lambda being translated reads (see <see cref="BindRow{T}"/>).</summary>
    private ShapedQuery? _rowOwner;

    /// <summary>The query whose rows (or groups) the operator being translated reads: the innermost one.</summary>
    private ShapedQuery? _rows;

    /// <summary>An operator on the groups of the GroupBy translated next has a subquery in its lambda, which can read the key.</summary>
    private bool _groupsReadInSubquery;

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

            case MethodCallExpression { Object: { } list } copy when CopiesCollection(copy):
                return TranslateSequence(list); // List<T>.ToArray()

            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } convert
                when convert.Type.IsAssignableFrom(convert.Operand.Type):
                return TranslateSequence(convert.Operand);
        }

        var resolved = Resolve(expression);
        switch (resolved)
        {
            case CollectionNavigationBinding navigation:
                return CreateNavigationQuery(navigation);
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

        ThrowIfUnknownMember(resolved);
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

        var groupsReadInSubquery = _groupsReadInSubquery;
        _groupsReadInSubquery = IsSequenceOfGroups(call.Arguments[0].Type)
                                && (groupsReadInSubquery || Enumerable.Range(1, call.Arguments.Count - 1).Any(i => IsLambda(call, i, 1) && HasSubquery(GetLambda(call, i), overGroups: true)));
        var source = TranslateSequence(call.Arguments[0]);
        _groupsReadInSubquery = groupsReadInSubquery && name == nameof(Queryable.GroupBy);
        if (source.Cardinality != ResultCardinality.Enumerable)
        {
            throw TranslationErrors.Untranslatable(call, $"'{name}' cannot follow a single-result operator.");
        }

        if (source.IsGrouping && name is not (nameof(Queryable.Where) or nameof(Queryable.Select) or nameof(Queryable.OrderBy)
                or nameof(Queryable.OrderByDescending) or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending)
                or nameof(Queryable.Count) or nameof(Queryable.LongCount) or nameof(Queryable.Any) or nameof(Queryable.All) or nameof(Queryable.Skip) or nameof(Queryable.Take)))
        {
            throw TranslationErrors.Untranslatable(
                call,
                $"'{name}' cannot be applied to the groups of GroupBy.",
                "Follow GroupBy with Select(g => new { g.Key, ... aggregates ... }).");
        }

        var outerRows = _rows;
        _rows = source;
        try
        {
            return ApplyOperator(source, call, name);
        }
        finally
        {
            _rows = outerRows;
        }
    }

    private ShapedQuery ApplyOperator(ShapedQuery source, MethodCallExpression call, string name)
    {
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

            case nameof(Queryable.Order) or nameof(Queryable.OrderDescending) when call.Arguments.Count == 1:
                return TranslateOrderBy(source, null, ascending: name == nameof(Queryable.Order), thenBy: false);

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

            case nameof(Queryable.DefaultIfEmpty) when call.Arguments.Count == 1:
                return TranslateDefaultIfEmpty(source);

            case nameof(Queryable.DefaultIfEmpty):
                throw TranslationErrors.Untranslatable(
                    call,
                    "DefaultIfEmpty with a default value is not supported.",
                    "Use DefaultIfEmpty() and replace the missing value in a following Select.");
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
        if (source.IsGrouping && !IsPaged(source))
        {
            var having = TranslatePredicate(Bind(predicate, source.Projection));
            source.Select = source.Select.WithGroupBy(source.Select.GroupBy, Sql.AndAlsoOptional(source.Select.Having, having));
            return source;
        }

        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct || source.Select.GroupBy.Count > 0)
        {
            source = Pushdown(source);
        }

        var sql = BindRow(predicate, source, TranslatePredicate);
        if (sql is SqlConstantExpression { Value: true })
        {
            return source;
        }

        source.Select = source.Select.WithPredicate(Sql.AndAlsoOptional(source.Select.Predicate, sql));
        return source;
    }

    /// <summary>
    /// Whether <paramref name="source"/> has a Skip or Take. HAVING is applied before them, so a condition on paged groups
    /// can't be added to it: like the other operators, it needs the groups projected first (<see cref="Pushdown"/>).
    /// </summary>
    private static bool IsPaged(ShapedQuery source) => source.Select.Limit is not null || source.Select.Offset is not null;

    private ShapedQuery TranslateSelect(ShapedQuery source, LambdaExpression selector)
    {
        if (selector.Body == selector.Parameters[0])
        {
            return source;
        }

        source = PrepareForProjection(source, UsesFilteredRequiredReference(selector.Body), HasSubquery(selector));
        source.Projection = BindRow(selector, source, TranslateProjection);
        if (source.Projection is GroupingBinding && !source.IsGrouping)
        {
            throw TranslationErrors.Untranslatable(selector, "a group cannot be projected.");
        }

        return source;
    }

    /// <summary>Makes <paramref name="source"/> a derived table when a new projection could not read its result rows otherwise.</summary>
    private ShapedQuery PrepareForProjection(ShapedQuery source, bool usesFilteredReference, bool hasSubquery)
    {
        if (source.Select.IsDistinct)
        {
            // DISTINCT applies to the projected values: a new projection must not change which rows are distinct.
            source = Pushdown(source);
        }
        else if (!source.CanAddJoins && !source.IsGrouping && usesFilteredReference)
        {
            // A required navigation to a filtered entity is an INNER JOIN that drops rows (Q-8): after Skip/Take or a
            // set operation it applies to the result rows, so the page is taken first (as Join does, Q-1).
            source = Pushdown(source);
        }
        else if (!source.IsGrouping && source.Select.GroupBy.Count > 0 && hasSubquery)
        {
            // Inside a subquery the database does not recognize a computed group key, and COUNT(*) would count the
            // subquery's rows: the groups are read from a derived table.
            source = Pushdown(source);
        }

        return source;
    }

    /// <summary>
    /// Translates a lambda over the rows of <paramref name="source"/>. Meanwhile a single-result subquery that refers to
    /// no outer entity (<c>db.Settings.First()</c>) can be joined to those rows.
    /// </summary>
    private T BindRow<T>(LambdaExpression lambda, ShapedQuery source, Func<Expression, T> translate)
    {
        var (outer, outerRows) = (_rowOwner, _rows);
        _rowOwner = source.Select.GroupBy.Count == 0 ? source : null;
        _rows = source;
        try
        {
            return translate(Bind(lambda, source.Projection));
        }
        finally
        {
            (_rowOwner, _rows) = (outer, outerRows);
        }
    }

    /// <summary>
    /// Whether <paramref name="lambda"/> reads another set or a collection navigation (<c>x.Key.Orders.Count()</c>).
    /// <paramref name="overGroups"/>: only where it can read the key, so not in an aggregate over the elements
    /// (<c>g.Sum(x => x.Orders.Count)</c>) that does not name it.
    /// </summary>
    private bool HasSubquery(LambdaExpression lambda, bool overGroups = false)
    {
        var finder = new SubqueryInLambdaFinder(_context.Model, overGroups);
        finder.Visit(lambda.Body);
        return finder.Found;
    }

    private sealed class SubqueryInLambdaFinder(IModel model, bool overGroups) : ExpressionVisitor
    {
        private bool _found;
        private bool _readsKey;

        public bool Found => _found;

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (!overGroups || node.Arguments is not [var source, ..] || !IsGroup(source.Type))
            {
                return base.VisitMethodCall(node);
            }

            foreach (var argument in node.Arguments.Skip(1))
            {
                var (found, readsKey) = (_found, _readsKey);
                (_found, _readsKey) = (false, false);
                Visit(argument);
                (_found, _readsKey) = (found || (_found && _readsKey), readsKey || _readsKey);
            }

            return node;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            _found |= node.Expression is not null && model.FindEntityType(node.Expression.Type)?.FindNavigation(node.Member.Name) is { IsCollection: true };
            _readsKey |= node is { Expression: not null, Member.Name: "Key" } && IsGroup(node.Expression.Type);
            return base.VisitMember(node);
        }

        protected override Expression VisitExtension(Expression node)
        {
            _found |= node is EntityQueryRootExpression;
            return node;
        }
    }

    private ShapedQuery TranslateOrderBy(ShapedQuery source, LambdaExpression? keySelector, bool ascending, bool thenBy)
    {
        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct)
        {
            source = Pushdown(source);
            if (!thenBy)
            {
                source.Select = source.Select.WithOrderings([]);
            }
        }
        else if (keySelector is not null)
        {
            source = PrepareForProjection(source, usesFilteredReference: false, HasSubquery(keySelector));
        }

        var orderings = new List<OrderingExpression>();
        var origin = keySelector ?? source.Projection; // Order() orders by the elements themselves
        foreach (var key in FlattenKey(keySelector is null ? source.Projection : BindRow(keySelector, source, TranslateProjection), origin))
        {
            if (IsEnumStoredAsText(key))
            {
                throw TranslationErrors.Untranslatable(
                    origin,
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
        if (source.IsGrouping && !IsPaged(source))
        {
            var failing = Negate(TranslatePredicate(Bind(predicate, source.Projection)));
            source.Select = source.Select.WithGroupBy(source.Select.GroupBy, Sql.AndAlsoOptional(source.Select.Having, failing));
            return ScalarResult(Sql.Not(Sql.Exists(AsExistsSubquery(source))), typeof(bool));
        }

        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct || source.Select.GroupBy.Count > 0)
        {
            source = Pushdown(source);
        }

        var sql = BindRow(predicate, source, TranslatePredicate);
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

        return CountRows(source, isLong: call.Method.Name == nameof(Queryable.LongCount));
    }

    /// <summary>The number of result rows of <paramref name="source"/>: after its paging, DISTINCT or grouping, so those go into a derived table.</summary>
    private ShapedQuery CountRows(ShapedQuery source, bool isLong)
    {
        if (source.IsGrouping)
        {
            source.Projection = ((GroupingBinding)source.Projection).Key;
        }

        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct || source.Select.GroupBy.Count > 0)
        {
            source = Pushdown(source);
        }

        var count = Sql.Count(isLong);
        return ScalarResult(count, count.Type, source.Select.WithOrderings([]).WithProjections([]));
    }

    private ShapedQuery TranslateAggregate(ShapedQuery source, MethodCallExpression call)
    {
        if (call.Arguments.Count == 2)
        {
            source = TranslateSelect(source, GetLambda(call, 1));
        }

        ProjectConstant(source);
        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct
            || (source.Select.GroupBy.Count > 0 && !source.IsGrouping))
        {
            source = Pushdown(source);
        }

        if (source.Projection is not ScalarBinding scalar)
        {
            throw TranslationErrors.Untranslatable(
                call,
                FindUntranslatableReason(source.Projection) ?? $"'{call.Method.Name}' needs a scalar value to aggregate.",
                "Select the value to aggregate, e.g. Sum(o => o.Total).");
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
        return ScalarResult(source.Projection is EntityBinding ? TranslateContainsEntity(source, item, call) : TranslateContainsSubquery(source, TranslateSql(item), call), typeof(bool));
    }

    /// <summary><c>query.Contains(entity)</c>: whether a row of the query has the entity's key.</summary>
    private SqlExpression TranslateContainsEntity(ShapedQuery source, Expression item, Expression origin)
    {
        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct || source.Select.GroupBy.Count > 0)
        {
            source = Pushdown(source);
        }

        var equal = StructuralEquality(source.Projection, ResolveOperand(item), origin);
        source.Select = source.Select.WithPredicate(Sql.AndAlsoOptional(source.Select.Predicate, equal));
        return Sql.Exists(AsExistsSubquery(source));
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
        // query's filters, joins and computed values (a missing row is null, not s ?? "none") inside the derived table.
        if (joinType == JoinType.Right)
        {
            ProjectConstant(outer);
            if (!outer.CanAddJoins || outer.Select.Predicate is not null || outer.Select.Tables.Count > 1 || !IsNullWithoutMatch(outer.Projection, outer.Select.Tables[0]))
            {
                outer = Pushdown(outer);
                outer.Projection = NullWhenMissing(outer);
            }
        }
        else if (!outer.CanAddJoins)
        {
            outer = Pushdown(outer);
        }

        var outerKey = TranslateProjection(Bind(outerKeySelector, outer.Projection));
        var innerProjection = AddJoin(outer, inner, joinType, innerProjectionBound =>
        {
            var innerKey = TranslateProjection(Bind(innerKeySelector, innerProjectionBound));
            return JoinKeyPredicate(outerKey, innerKey, call);
        });

        var outerProjection = joinType == JoinType.Right ? DefaultWhenMissing(MakeNullable(outer.Projection)) : outer.Projection;
        if (joinType == JoinType.Left)
        {
            innerProjection = DefaultWhenMissing(innerProjection);
        }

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
        if (joinType is JoinType.Left or JoinType.OuterApply)
        {
            ProjectConstant(inner);
        }

        var simple = inner.Select.Tables.Count == 1 && inner.Select.Tables[0] is TableExpression && inner.Select.Predicate is null
                     && inner.Select.Limit is null && inner.Select.Offset is null && !inner.Select.IsDistinct && inner.Select.GroupBy.Count == 0
                     && !HasCollections(inner.Projection)
                     && (joinType != JoinType.Left || IsNullWithoutMatch(inner.Projection, inner.Select.Tables[0]));
        if (simple)
        {
            table = inner.Select.Tables[0];
            innerProjection = ReplaceOwner(inner.Projection, outer);
        }
        else
        {
            var pushed = Pushdown(inner, keepOrderings: false);
            table = pushed.Select.Tables[0];
            if (joinType is JoinType.Left or JoinType.OuterApply)
            {
                pushed.Projection = NullWhenMissing(pushed);
                table = pushed.Select.Tables[0];
            }

            innerProjection = ReplaceOwner(pushed.Projection, outer);
            inner = pushed;
        }

        var predicate = predicateFactory(innerProjection);
        predicate = Sql.AndAlsoOptional(predicate, innerPredicate);
        var nullable = joinType is JoinType.Left or JoinType.OuterApply;
        if (nullable)
        {
            innerProjection = MakeNullable(innerProjection);
            inner.Identifier = MakeNullable(inner.Identifier);
        }

        if (joinType == JoinType.Right)
        {
            outer.Projection = MakeNullable(outer.Projection);
            outer.Identifier = MakeNullable(outer.Identifier);
        }

        var actualJoinType = joinType == JoinType.Inner && predicate is null ? JoinType.Cross : joinType;
        outer.Select = outer.Select.WithTables([.. outer.Select.Tables, new JoinExpression(actualJoinType, table, predicate)]);
        outer.Identifier = outer.Identifier is null || inner.Identifier is null ? null : [.. outer.Identifier, .. inner.Identifier];
        return innerProjection;
    }

    private SqlExpression? JoinKeyPredicate(Expression outerKey, Expression innerKey, Expression origin)
    {
        ThrowIfUnknownObject(outerKey, origin);
        ThrowIfUnknownObject(innerKey, origin);
        var outerParts = JoinKeyParts(outerKey, origin).ToList();
        var innerParts = JoinKeyParts(AlignMembers(outerKey, innerKey, origin), origin).ToList();
        if (outerParts.Count != innerParts.Count)
        {
            throw TranslationErrors.Untranslatable(origin, "the join keys do not have the same shape.");
        }

        SqlExpression? predicate = null;
        for (var i = 0; i < outerParts.Count; i++)
        {
            CheckSameConversion(outerParts[i], innerParts[i], origin);
            predicate = Sql.AndAlsoOptional(predicate, Sql.Equal(outerParts[i], innerParts[i]));
        }

        return predicate;
    }

    /// <summary>The values of a join key. An entity is compared by its primary key: its other columns can be NULL.</summary>
    private IEnumerable<SqlExpression> JoinKeyParts(Expression key, Expression origin)
        => key switch
        {
            EntityBinding { EntityType.IsKeyless: false } entity => entity.KeyColumns,
            NewExpression { Arguments.Count: > 0 } @new => @new.Arguments.SelectMany(a => JoinKeyParts(a, origin)),
            _ => Flatten(key, origin, forDistinct: true).Select(p => p.Sql),
        };

    /// <summary>
    /// Whether every value of an optional join's inner projection is a column of the joined table, so it is NULL when no
    /// row matches. A constant or a value of the outer row is not: it has to be computed inside a derived table.
    /// </summary>
    private static bool IsNullWithoutMatch(Expression projection, TableExpressionBase table)
        => projection switch
        {
            ScalarBinding scalar => scalar.Sql is ColumnExpression column && column.TableAlias == table.Alias,
            EntityBinding or ComplexBinding => true,
            _ => false,
        };

    /// <summary>
    /// <c>query.DefaultIfEmpty()</c>: one row left-joined to the query, so an empty query gives a row without values.
    /// </summary>
    private ShapedQuery TranslateDefaultIfEmpty(ShapedQuery source)
    {
        ProjectConstant(source);
        var pushed = Pushdown(source);
        pushed.Projection = NullWhenMissing(pushed);
        var one = Sql.ApplyDefaultTypeMapping(Sql.Constant(1));
        var row = new SelectExpression([new ProjectionExpression(one, "c")], []).WithAlias(_context.CreateTableAlias("e"));
        var always = new SqlBinaryExpression(SqlBinaryOperator.Equal, one, one, typeof(bool), Sql.BoolTypeMapping);
        pushed.Select = pushed.Select.WithTables([row, new JoinExpression(JoinType.Left, pushed.Select.Tables[0], always)]);
        pushed.Projection = DefaultWhenMissing(MakeNullable(pushed.Projection));
        pushed.Identifier = MakeNullable(pushed.Identifier);
        return pushed;
    }

    /// <summary>
    /// Makes a constant or captured value that is the whole element a value of the SQL query, for operators that need a
    /// column: an aggregate, or an optional join (a missing element is null, not the constant).
    /// </summary>
    private void ProjectConstant(ShapedQuery query)
    {
        if (query.Projection is ConstantExpression { Value: not null } or QueryParameterExpression && IsScalarType(query.Projection.Type))
        {
            query.Projection = new ScalarBinding(Sql.ApplyDefaultTypeMapping(TranslateSql(query.Projection)), query.Projection.Type);
        }
    }

    /// <summary>
    /// An anonymous or DTO element read from a derived table that an optional join adds: null when no row matches. The
    /// derived table gets a constant column to tell that from a row of NULLs.
    /// </summary>
    private Expression NullWhenMissing(ShapedQuery pushed)
    {
        if (pushed.Projection is not (NewExpression or MemberInitExpression) || pushed.Projection.Type.IsValueType
            || pushed.Select.Tables is not [SelectExpression derived])
        {
            return pushed.Projection;
        }

        var marker = Sql.ApplyDefaultTypeMapping(Sql.Constant(1));
        var name = UniqueName(derived.Projections.Select(p => p.Alias).ToHashSet(StringComparer.OrdinalIgnoreCase), "m");
        pushed.Select = pushed.Select.WithTables([derived.WithProjections([.. derived.Projections, new ProjectionExpression(marker, name)])]);
        var exists = Sql.IsNotNull(new ColumnExpression(name, derived.Alias!, typeof(int), marker.TypeMapping, isNullable: true));
        return Expression.Condition(new ScalarBinding(exists, typeof(bool)), pushed.Projection, Expression.Constant(null, pushed.Projection.Type));
    }

    /// <summary>
    /// The element of an optional join's inner sequence. A missing value of a non-nullable type is its default, as in
    /// LINQ (<c>Select(o => o.Quantity).DefaultIfEmpty()</c> gives 0).
    /// </summary>
    private Expression DefaultWhenMissing(Expression projection)
        => projection is ScalarBinding scalar && scalar.Type.IsValueType && Nullable.GetUnderlyingType(scalar.Type) is null
            ? new ScalarBinding(OrDefaultValue(scalar.Sql, projection), scalar.Type)
            : projection;

    private ShapedQuery TranslateGroupJoin(ShapedQuery outer, MethodCallExpression call)
    {
        var outerKeySelector = GetLambda(call, 2);
        var innerKeySelector = GetLambda(call, 3);
        var resultSelector = GetLambda(call, 4);
        outer = PrepareForProjection(
            outer,
            UsesFilteredRequiredReference(outerKeySelector.Body) || UsesFilteredRequiredReference(resultSelector.Body),
            hasSubquery: true); // the group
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

        if (defaultIfEmpty)
        {
            ProjectConstant(inner);
        }

        Expression innerProjection;
        var simple = inner.Select.Tables.Count == 1 && inner.Select.Tables[0] is TableExpression
                     && inner.Select.Limit is null && inner.Select.Offset is null && !inner.Select.IsDistinct && inner.Select.GroupBy.Count == 0
                     && (!defaultIfEmpty || IsNullWithoutMatch(inner.Projection, inner.Select.Tables[0]));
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
            if (defaultIfEmpty)
            {
                pushed.Projection = NullWhenMissing(pushed);
            }

            var joinType = defaultIfEmpty ? JoinType.OuterApply : JoinType.CrossApply;
            outer.Select = outer.Select.WithTables([.. outer.Select.Tables, new JoinExpression(joinType, pushed.Select.Tables[0], null)]);
            innerProjection = ReplaceOwner(pushed.Projection, outer);
            inner = pushed;
        }

        if (defaultIfEmpty)
        {
            innerProjection = DefaultWhenMissing(MakeNullable(innerProjection));
            inner.Identifier = MakeNullable(inner.Identifier);
        }

        outer.Identifier = outer.Identifier is null || inner.Identifier is null ? null : [.. outer.Identifier, .. inner.Identifier];
        outer.Projection = call.Arguments.Count == 3
            ? TranslateProjection(Bind(GetLambda(call, 2), outer.Projection, innerProjection))
            : innerProjection;
        return outer;
    }

    // ------------------------------------------------------------------ grouping

    private static bool IsSequenceOfGroups(Type type) => type.IsGenericType && type.GetGenericArguments() is [var element] && IsGroup(element);

    private static bool IsGroup(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IGrouping<,>);

    private ShapedQuery TranslateGroupBy(ShapedQuery source, MethodCallExpression call)
    {
        var readInSubquery = _groupsReadInSubquery
                             || Enumerable.Range(2, call.Arguments.Count - 2).Any(i => IsLambda(call, i, 2) && HasSubquery(GetLambda(call, i)));
        _groupsReadInSubquery = false;
        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct || source.Select.GroupBy.Count > 0)
        {
            source = Pushdown(source);
        }

        var keySelector = GetLambda(call, 1);
        var key = TranslateProjection(Bind(keySelector, source.Projection));
        ThrowIfUnknownObject(key, keySelector);
        var groupBy = new List<SqlExpression>();
        var keyParts = Flatten(key, keySelector);
        if ((!_context.Provider.SupportsSubqueriesInAggregates && keyParts.Any(p => SubqueryFinder.Contains(p.Sql)))
            || (readInSubquery && keyParts.Any(p => p.Sql is not (ColumnExpression or SqlConstantExpression or SqlParameterExpression))))
        {
            // SQL Server cannot group by a subquery (Msg 144), and a subquery over the groups can only read a key that is
            // a column: a derived table computes the key first.
            var values = Flatten(key, keySelector, forDistinct: true).Select(p => Sql.ApplyDefaultTypeMapping(p.Sql)).ToList();
            if (values.All(v => v.TypeMapping is not null))
            {
                source = PushdownWith(source, values, out var keyColumns);
                key = RemapFlattened(key, keyColumns, source);
                keyParts = Flatten(key, keySelector);
            }
        }

        foreach (var (sql, _) in keyParts)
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

        // The row identifier holds the keys of every joined row: only the element's own when nothing repeats it.
        var hasDistinctElements = element is EntityBinding { EntityType.IsKeyless: false } entity
                                  && source.Identifier is { Count: > 0 } identifier && identifier.All(i => entity.KeyColumns.Contains(i, SqlExpressionKeyComparer.Instance));
        var rowMarker = CreateRowMarker(AliasesOf(source.Select), source.Identifier ?? [], element, key);
        source.Select = source.Select.WithGroupBy(groupBy, null).WithOrderings([]);
        source.Identifier = groupBy;

        if (resultSelector is not null)
        {
            var group = new GroupingBinding(key, element, resultSelector.Parameters[1].Type) { HasDistinctElements = hasDistinctElements, RowMarker = rowMarker };
            source.Projection = group;
            _rows = source;
            source.Projection = TranslateProjection(Bind(resultSelector, key, group));
            return source;
        }

        var groupingType = call.Type.GetGenericArguments()[0];
        source.Projection = new GroupingBinding(key, element, groupingType) { HasDistinctElements = hasDistinctElements, RowMarker = rowMarker };
        return source;
    }

    /// <summary>
    /// The <see cref="GroupingBinding.RowMarker"/> of the rows of the tables <paramref name="aliases"/>: a column that is
    /// not nullable, or a constant computed from a nullable one.
    /// </summary>
    private SqlExpression? CreateRowMarker(HashSet<string> aliases, IEnumerable<SqlExpression> identifier, params Expression[] projections)
    {
        var finder = new RowColumnFinder(aliases);
        foreach (var sql in identifier)
        {
            finder.Visit(sql);
        }

        foreach (var projection in projections)
        {
            new ProjectionSqlVisitor(finder).Visit(projection);
        }

        if (finder.Column is not { IsNullable: true } nullable)
        {
            return finder.Column;
        }

        var one = Sql.ApplyDefaultTypeMapping(Sql.Constant(1));
        return Sql.Case([new CaseWhenClause(Sql.IsNull(nullable), one)], one);
    }

    /// <summary>Finds a column of the given tables, preferably one that is not nullable.</summary>
    private sealed class RowColumnFinder(HashSet<string> aliases) : SqlExpressionVisitor
    {
        public ColumnExpression? Column { get; private set; }

        protected internal override SqlExpression VisitColumn(ColumnExpression node)
        {
            if (aliases.Contains(node.TableAlias) && (Column is null || (Column.IsNullable && !node.IsNullable)))
            {
                Column = node;
            }

            return node;
        }

        protected internal override SqlExpression VisitSelect(SelectExpression node) => node;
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

        if (source1.Projection is EntityBinding { Includes: var includes1 } && source2.Projection is EntityBinding { Includes: var includes2 } && !SameIncludes(includes1, includes2))
        {
            throw TranslationErrors.Untranslatable(
                call,
                "both sides of a set operation must include the same navigations.",
                "Apply Include to the result, e.g. a.Union(b).Include(...).");
        }

        var operand1 = PrepareSetOperand(source1);
        var operand2 = PrepareSetOperand(source2);
        operand2.Projection = AlignMembers(operand1.Projection, operand2.Projection, call);
        var parts1 = Flatten(operand1.Projection, call, forDistinct: true);
        var parts2 = Flatten(operand2.Projection, call, forDistinct: true);
        if (parts1.Count != parts2.Count)
        {
            throw TranslationErrors.Untranslatable(call, "both sides of a set operation must project the same shape.");
        }

        var alias = _context.CreateTableAlias(operand1.Select.Tables.Count > 0 && operand1.Select.Tables[0].Alias is { } a ? a : "u");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var projections1 = new List<ProjectionExpression>(parts1.Count);
        var projections2 = new List<ProjectionExpression>(parts1.Count);
        var columns = new List<SqlExpression>(parts1.Count);
        for (var i = 0; i < parts1.Count; i++)
        {
            var name = UniqueName(names, parts1[i].Name);
            var left = parts1[i].Sql;
            var right = parts2[i].Sql;
            right = InSameConversion(left, right, call);
            var mapping = left.TypeMapping ?? right.TypeMapping;
            left = Sql.ApplyTypeMapping(left, mapping)!;
            right = Sql.ApplyTypeMapping(right, mapping)!;
            left = Sql.ApplyDefaultTypeMapping(left);
            right = Sql.ApplyDefaultTypeMapping(right);
            if (operand1.Select.IsDistinct || right is SqlConstantExpression { Value: null })
            {
                left = TypedNull(left);
            }

            if (operand2.Select.IsDistinct)
            {
                right = TypedNull(right);
            }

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
        result.Projection = RemapFlattened(operand1.Projection, columns, result, type is SetOperationType.Union or SetOperationType.Concat ? operand2.Projection : null);
        result.Identifier = type == SetOperationType.Concat ? null : columns;
        return result;
    }

    /// <summary>
    /// A NULL constant with its type. PostgreSQL gives a derived table's or a DISTINCT query's column of untyped NULLs the
    /// type text, which nothing around it can combine or compare with another type.
    /// </summary>
    private SqlExpression TypedNull(SqlExpression sql)
        => sql is SqlConstantExpression { Value: null, TypeMapping: { } mapping } ? Sql.Convert(sql, sql.Type, mapping) : sql;

    /// <summary>
    /// <paramref name="other"/> with the members of its object initializers in the order of <paramref name="shape"/>: the
    /// values of the two are paired by position (<see cref="Flatten"/>), but C# lets each side write them in any order.
    /// </summary>
    private static Expression AlignMembers(Expression shape, Expression other, Expression origin)
    {
        switch (shape, other)
        {
            case (NewExpression a, NewExpression b) when a.Type == b.Type:
                if (a.Constructor != b.Constructor)
                {
                    throw TranslationErrors.Untranslatable(origin, "both sides must use the same constructor.");
                }

                return b.Update(b.Arguments.Select((argument, i) => AlignMembers(a.Arguments[i], argument, origin)).ToArray());

            case (MemberInitExpression a, MemberInitExpression b):
            {
                var bindings = new List<MemberBinding>(b.Bindings.Count);
                foreach (var binding in a.Bindings)
                {
                    if (b.Bindings.FirstOrDefault(x => SameMember(x.Member, binding.Member)) is not { } match)
                    {
                        break;
                    }

                    bindings.Add(binding is MemberAssignment x && match is MemberAssignment y ? y.Update(AlignMembers(x.Expression, y.Expression, origin)) : match);
                }

                if (bindings.Count != a.Bindings.Count || bindings.Count != b.Bindings.Count)
                {
                    throw TranslationErrors.Untranslatable(origin, "both sides must set the same members in their object initializers.");
                }

                return b.Update((NewExpression)AlignMembers(a.NewExpression, b.NewExpression, origin), bindings);
            }

            case (ConditionalExpression a, ConditionalExpression b) when IsOptionalElement(a, out _) && IsOptionalElement(b, out _):
                return b.Update(b.Test, AlignMembers(a.IfTrue, b.IfTrue, origin), b.IfFalse);

            default:
                return other;
        }
    }

    private static bool SameIncludes(IncludeNode a, IncludeNode b)
        => a.FilterKey == b.FilterKey && a.Children.Count == b.Children.Count
           && a.Children.All(child => b.Children.Find(other => ReferenceEquals(other.Navigation, child.Navigation)) is { } match && SameIncludes(child, match));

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

        /// <summary><c>Expression.Invoke(lambda, arguments)</c> is the lambda's body for the arguments.</summary>
        protected override Expression VisitInvocation(InvocationExpression node)
            => base.VisitInvocation(node) is var visited && visited is InvocationExpression { Expression: var target, Arguments: var arguments }
               && Unquote(target) is LambdaExpression invoked
                ? Bind(invoked, [.. arguments])
                : visited;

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
