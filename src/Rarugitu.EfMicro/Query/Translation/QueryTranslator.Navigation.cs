using System.Linq.Expressions;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>Query roots, global query filters (FLT-1..FLT-4), navigations (REL-2), Include (REL-3, REL-6) and pushdown.</summary>
internal sealed partial class QueryTranslator
{
    // ------------------------------------------------------------------ roots and filters

    /// <summary>Creates <c>SELECT … FROM table</c> for an entity type with its active query filters applied.</summary>
    public ShapedQuery CreateRoot(IEntityType entityType, bool applyFilters = true)
    {
        var alias = _context.CreateTableAlias(entityType.ClrType.Name);
        var table = new TableExpression(entityType.TableName, entityType.Schema, alias);
        var query = new ShapedQuery(new SelectExpression([], [table]), Expression.Empty());
        var binding = new EntityBinding(entityType, CreateColumns(entityType, alias, nullable: false), isNullable: false, query);
        query.Projection = binding;
        query.Identifier = entityType.PrimaryKey is { } key ? key.Properties.Select(p => binding.Columns[p]).ToList() : null;
        if (applyFilters)
        {
            ApplyFilters(query, binding);
        }

        return query;
    }

    private static Dictionary<IProperty, SqlExpression> CreateColumns(IEntityType entityType, string alias, bool nullable)
    {
        var columns = new Dictionary<IProperty, SqlExpression>(ReferenceEqualityComparer.Instance);
        foreach (var property in entityType.ColumnProperties)
        {
            var isNullable = nullable || property.IsNullable || property.ComplexPath.Any(c => c.IsNullable);
            columns[property] = new ColumnExpression(property.ColumnName, alias, property.ClrType, property.TypeMapping, isNullable);
        }

        return columns;
    }

    /// <summary>ANDs the entity type's active filters (FLT-1, FLT-2) into the query's WHERE clause.</summary>
    private void ApplyFilters(ShapedQuery query, EntityBinding binding)
    {
        if (TranslateFilters(binding) is { } predicate)
        {
            query.Select = query.Select.WithPredicate(Sql.AndAlsoOptional(query.Select.Predicate, predicate));
        }
    }

    /// <summary>
    /// Translates the active filters of <paramref name="binding"/>'s entity type over its columns. Captured context
    /// members become runtime parameters evaluated against the executing context (FLT-3). Inside a filter that queries its
    /// own entity type, that filter alone is left out.
    /// </summary>
    internal SqlExpression? TranslateFilters(EntityBinding binding, Func<IQueryFilter, bool>? include = null)
    {
        SqlExpression? predicate = null;
        foreach (var filter in _context.ActiveFilters(binding.EntityType))
        {
            if ((include is not null && !include(filter)) || !_context.TryEnterFilter(filter))
            {
                continue;
            }

            try
            {
                var lambda = _context.GetParameterizedFilter(filter);
                predicate = Sql.AndAlsoOptional(predicate, TranslatePredicate(Bind(lambda, binding)));
            }
            finally
            {
                _context.ExitFilter(filter);
            }

            binding.DropReferencesWithoutAllFilters();
        }

        return predicate;
    }

    // ------------------------------------------------------------------ navigations

    /// <summary>The dependents of a collection navigation as a correlated query (<c>WHERE o.CustomerId = c.Id</c>).</summary>
    internal ShapedQuery CreateNavigationQuery(EntityBinding parent, INavigation navigation)
    {
        var query = CreateRoot(navigation.TargetEntityType);
        var target = (EntityBinding)query.Projection;
        var correlation = NavigationPredicate(parent, target, navigation);
        query.Select = query.Select.WithPredicate(Sql.AndAlsoOptional(correlation, query.Select.Predicate));
        return query;
    }

    /// <summary>
    /// The elements of a collection navigation the query itself reads (<c>Select(c => c.Orders)</c>), with what an Include
    /// before it loads below them (<c>Include(c => c.Orders).ThenInclude(o => o.Lines)</c>).
    /// </summary>
    internal ShapedQuery CreateNavigationQuery(CollectionNavigationBinding collection)
    {
        var query = CreateNavigationQuery(collection.Parent, collection.Navigation);
        query.Projection = WithIncludesOf(collection.Parent, collection.Navigation, (EntityBinding)query.Projection);
        return query;
    }

    private static EntityBinding WithIncludesOf(EntityBinding parent, INavigation navigation, EntityBinding target)
    {
        if (parent.Includes.Children.Find(c => ReferenceEquals(c.Navigation, navigation)) is not { Children.Count: > 0 } include)
        {
            return target;
        }

        var includes = new IncludeNode(null);
        includes.Children.AddRange(include.Children);
        return new EntityBinding(target.EntityType, target.Columns, target.IsNullable, target.Owner) { Includes = includes, JoinedReferences = target.JoinedReferences };
    }

    private SqlExpression NavigationPredicate(EntityBinding source, EntityBinding target, INavigation navigation)
    {
        var foreignKey = navigation.ForeignKey;
        SqlExpression? predicate = null;
        for (var i = 0; i < foreignKey.Properties.Count; i++)
        {
            var (left, right) = navigation.IsOnDependent
                ? (source.Columns[foreignKey.Properties[i]], target.Columns[foreignKey.PrincipalKey.Properties[i]])
                : (source.Columns[foreignKey.PrincipalKey.Properties[i]], target.Columns[foreignKey.Properties[i]]);
            predicate = Sql.AndAlsoOptional(predicate, Sql.Equal(left, right));
        }

        return predicate!;
    }

    /// <summary>
    /// Joins a reference navigation (REL-2): INNER JOIN when the relationship is required, LEFT JOIN when it is optional
    /// or the source may be absent. A target with query filters is joined as a filtered derived table; a required
    /// navigation still uses an INNER JOIN, as in EF Core, so a dependent whose principal is filtered out is filtered
    /// out too (it never shows a null required navigation). Apart from that case, reference joins never change the
    /// number of rows, so they can be added to any query. The filtered INNER JOIN removes rows, so it must apply to the
    /// query's result rows: a query that cannot take joins (paged, DISTINCT, set operation) is pushed down before the
    /// navigation is bound (<see cref="UsesFilteredRequiredReference"/> in Select, <see cref="IncludesFilteredRequiredReference(Expression)"/>
    /// for Include), as Join and SelectMany are (Q-1): the page is taken first, then rows with a hidden principal are
    /// dropped, as in EF Core.
    /// </summary>
    internal EntityBinding BindReferenceNavigation(EntityBinding source, INavigation navigation)
    {
        if (source.JoinedReferences.TryGetValue(navigation, out var joined))
        {
            return WithIncludesOf(source, navigation, joined.WithOwner(source.Owner));
        }

        var targetType = navigation.TargetEntityType;
        var filtered = _context.ActiveFilters(targetType).Any();
        var optional = source.IsNullable || !navigation.IsOnDependent || !navigation.ForeignKey.IsRequired;
        TableExpressionBase table;
        IReadOnlyDictionary<IProperty, SqlExpression> columns;
        var leftOut = _context.FiltersLeftOut;
        if (filtered)
        {
            var root = Pushdown(CreateRoot(targetType), keepOrderings: false);
            table = root.Select.Tables[0];
            columns = ((EntityBinding)root.Projection).Columns;
        }
        else
        {
            var alias = _context.CreateTableAlias(targetType.ClrType.Name);
            table = new TableExpression(targetType.TableName, targetType.Schema, alias);
            columns = CreateColumns(targetType, alias, nullable: false);
        }

        var target = new EntityBinding(targetType, columns, isNullable: false, source.Owner);
        var predicate = NavigationPredicate(source, target, navigation);
        if (optional)
        {
            target = (EntityBinding)MakeNullable(target);
        }

        var owner = source.Owner;
        owner.Select = owner.Select.WithTables([.. owner.Select.Tables, new JoinExpression(optional ? JoinType.Left : JoinType.Inner, table, predicate)]);
        if (owner.Select.GroupBy.Count > 0 && source.KeyColumns.All(key => owner.Select.GroupBy.Contains(key, SqlExpressionKeyComparer.Instance)))
        {
            // The entity is (part of) the group key (g.Key.Customer): its related entity is the same in the whole group,
            // so grouping by it too changes no group and lets the query read it.
            owner.Select = owner.Select.WithGroupBy([.. owner.Select.GroupBy, .. target.Columns.Values], owner.Select.Having);
        }

        target.LacksFilters = _context.FiltersLeftOut != leftOut;
        source.JoinedReferences[navigation] = target;
        return WithIncludesOf(source, navigation, target);
    }

    /// <summary>Whether binding <paramref name="navigation"/> joins a filtered target with an INNER JOIN (which removes rows).</summary>
    private bool IsFilteredRequiredReference(INavigation navigation)
        => !navigation.IsCollection && navigation.IsOnDependent && navigation.ForeignKey.IsRequired
           && _context.ActiveFilters(navigation.TargetEntityType).Any();

    /// <summary>
    /// Whether <paramref name="expression"/> (a lambda body before binding) reads a required reference navigation to an
    /// entity type with query filters (<c>r.Doc.Title</c>). Errs on the side of true: the result only decides a push-down.
    /// </summary>
    internal bool UsesFilteredRequiredReference(Expression expression)
    {
        var finder = new FilteredReferenceFinder(this);
        finder.Visit(expression);
        return finder.Found;
    }

    /// <summary>Whether an entity in <paramref name="projection"/> includes a reference joined with a filtered INNER JOIN.</summary>
    internal bool IncludesFilteredRequiredReference(Expression projection)
    {
        var finder = new FilteredReferenceFinder(this);
        finder.Visit(projection);
        return finder.Found;
    }

    private bool IncludesFilteredRequiredReference(IncludeNode node)
        => node.Children.Any(child => !child.Navigation!.IsCollection
                                      && (IsFilteredRequiredReference(child.Navigation) || IncludesFilteredRequiredReference(child)));

    private sealed class FilteredReferenceFinder(QueryTranslator translator) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node) => Found ? node : base.Visit(node);

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression is not null
                && translator._context.Model.FindEntityType(node.Expression.Type) is { } entityType
                && entityType.FindNavigation(node.Member.Name) is { } navigation
                && translator.IsFilteredRequiredReference(navigation))
            {
                Found = true;
                return node;
            }

            return base.VisitMember(node);
        }

        protected override Expression VisitExtension(Expression node)
        {
            // Included references of an entity in a translated projection are joined to the same query.
            if (node is EntityBinding entity && translator.IncludesFilteredRequiredReference(entity.Includes))
            {
                Found = true;
            }

            return node;
        }
    }

    // ------------------------------------------------------------------ Include

    private ShapedQuery TranslateInclude(MethodCallExpression call)
    {
        var source = TranslateSequence(call.Arguments[0]);
        if (source.Projection is not EntityBinding entity)
        {
            throw TranslationErrors.Untranslatable(call, "Include can only be applied to a query returning entities.", "Apply Include before Select.");
        }

        if (call.Method.Name == nameof(MicroQueryableExtensions.Include))
        {
            if (call.Arguments[1] is ConstantExpression { Value: string path })
            {
                var node = entity.Includes;
                ITypeBase type = entity.EntityType;
                foreach (var name in path.Split('.', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    var navigation = FindNavigation((IEntityType)type, name, call);
                    node = node.GetOrAdd(navigation);
                    type = navigation.TargetEntityType;
                }

                source.LastInclude = node;
                return source;
            }

            var lambda = GetLambda(call, 1);
            source.LastInclude = ParseIncludePath(lambda, entity.EntityType, entity.Includes);
            return source;
        }

        var previous = source.LastInclude?.Navigation
                       ?? throw TranslationErrors.Untranslatable(call, "ThenInclude must follow Include.");
        source.LastInclude = ParseIncludePath(GetLambda(call, 1), previous.TargetEntityType, source.LastInclude);
        return source;
    }

    private static IncludeNode ParseIncludePath(LambdaExpression lambda, IEntityType entityType, IncludeNode node)
    {
        var filters = new List<MethodCallExpression>();
        var current = StripConvert(lambda.Body);
        while (current is MethodCallExpression call && IsSequenceOperator(call.Method)
               && call.Method.Name is nameof(Queryable.Where) or nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending)
                   or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending) or nameof(Queryable.Skip) or nameof(Queryable.Take)
                   or nameof(Enumerable.AsEnumerable))
        {
            if (call.Method.Name != nameof(Enumerable.AsEnumerable))
            {
                filters.Insert(0, call);
            }

            current = StripConvert(call.Arguments[0]);
        }

        var members = new List<string>();
        while (current is MemberExpression member)
        {
            members.Insert(0, member.Member.Name);
            current = StripConvert(member.Expression!);
        }

        if (current != lambda.Parameters[0] || members.Count == 0)
        {
            throw TranslationErrors.Untranslatable(
                lambda,
                "an Include path must be a chain of navigations, optionally ending with Where/OrderBy/Skip/Take on a collection.",
                "Use Include(o => o.Customer) or Include(c => c.Orders.Where(o => o.Total > 10)) and ThenInclude for further levels.");
        }

        var type = entityType;
        foreach (var name in members)
        {
            var navigation = FindNavigation(type, name, lambda);
            node = node.GetOrAdd(navigation);
            type = navigation.TargetEntityType;
        }

        if (filters.Count > 0)
        {
            if (!node.Navigation!.IsCollection)
            {
                throw TranslationErrors.Untranslatable(lambda, "only collection navigations can be filtered in Include.");
            }

            var key = string.Join("|", filters.Select(f => ExpressionPrinter.Print(f, int.MaxValue)));
            if (node.FilterKey is not null && node.FilterKey != key)
            {
                throw TranslationErrors.Untranslatable(
                    lambda,
                    $"the navigation '{node.Navigation.Name}' is included with different filters.",
                    "Use the same filter for every Include of a navigation, or apply it only once.");
            }

            node.Filters.Clear();
            node.Filters.AddRange(filters);
            node.FilterKey = key;
        }

        return node;
    }

    private static INavigation FindNavigation(IEntityType entityType, string name, Expression origin)
        => entityType.FindNavigation(name)
           ?? throw TranslationErrors.Untranslatable(
               origin,
               $"'{entityType.DisplayName}.{name}' is not a navigation.",
               entityType.Navigations.Count == 0
                   ? $"'{entityType.DisplayName}' has no navigations."
                   : $"The navigations of '{entityType.DisplayName}' are: {string.Join(", ", entityType.Navigations.Select(n => n.Name))}.");

    private static Expression StripConvert(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs or ExpressionType.Quote } unary)
        {
            expression = unary.Operand;
        }

        return expression;
    }

    /// <summary>The query loading an included collection: the correlated navigation query plus the filtered-Include operators.</summary>
    internal ShapedQuery CreateIncludeQuery(EntityBinding parent, IncludeNode node)
    {
        var query = CreateNavigationQuery(parent, node.Navigation!);
        foreach (var filter in node.Filters)
        {
            query = filter.Method.Name switch
            {
                nameof(Queryable.Where) => TranslateWhere(query, GetLambda(filter, 1)),
                nameof(Queryable.OrderBy) => TranslateOrderBy(query, GetLambda(filter, 1), ascending: true, thenBy: false),
                nameof(Queryable.OrderByDescending) => TranslateOrderBy(query, GetLambda(filter, 1), ascending: false, thenBy: false),
                nameof(Queryable.ThenBy) => TranslateOrderBy(query, GetLambda(filter, 1), ascending: true, thenBy: true),
                nameof(Queryable.ThenByDescending) => TranslateOrderBy(query, GetLambda(filter, 1), ascending: false, thenBy: true),
                nameof(Queryable.Skip) => TranslateSkip(query, filter.Arguments[1]),
                _ => TranslateTake(query, filter.Arguments[1]),
            };
        }

        // Q-8: an element whose included required principal is filtered out is dropped by an INNER JOIN inside the
        // collection's query (after its page), so single and split queries agree; in a single query the element is
        // joined with a LEFT JOIN, where the reference join would only null the navigation. The collection's query
        // projects the joined principal's columns too, and the plan compiler reads the included reference from them
        // (the join is reused, not repeated: PlanCompiler.JoinCollection).
        if (query.Projection is EntityBinding && IncludesFilteredRequiredReference(node))
        {
            if (!query.CanAddJoins)
            {
                // A principal the collection's own Where/OrderBy joined (before its page) is read from the page.
                query = Pushdown(query, includedReferences: node);
            }

            BindFilteredRequiredReferences((EntityBinding)query.Projection, node);
        }

        return query;
    }

    private void BindFilteredRequiredReferences(EntityBinding entity, IncludeNode node)
    {
        foreach (var child in node.Children)
        {
            if (!child.Navigation!.IsCollection && (IsFilteredRequiredReference(child.Navigation) || IncludesFilteredRequiredReference(child)))
            {
                BindFilteredRequiredReferences(BindReferenceNavigation(entity, child.Navigation), child);
            }
        }
    }

    // ------------------------------------------------------------------ pushdown

    /// <summary>
    /// Wraps the query in a derived table (<c>SELECT … FROM (SELECT …) AS alias</c>) so further operators apply to its
    /// result rows (operators after Take/Skip/Distinct/GroupBy). Every SQL value the projection, the identifier, the
    /// orderings and correlated collection queries use is projected under a unique name and remapped.
    /// </summary>
    /// <param name="query">The query to wrap.</param>
    /// <param name="keepOrderings">Whether the outer query keeps the orderings.</param>
    /// <param name="includedReferences">
    /// For an included collection's query (its projection an entity): the Include node whose reference children already
    /// joined inside the query (<see cref="EntityBinding.JoinedReferences"/>) stay readable from the derived table, so
    /// they are not joined again (Q-8). Other joined references are dropped, as for any push-down.
    /// </param>
    internal ShapedQuery Pushdown(ShapedQuery query, bool keepOrderings = true, IncludeNode? includedReferences = null)
    {
        if (query.IsGrouping)
        {
            throw TranslationErrors.Untranslatable(
                query.Projection,
                "this operator cannot follow GroupBy directly.",
                "Project the groups first: GroupBy(...).Select(g => new { g.Key, Count = g.Count() }).");
        }

        var select = query.Select;
        var firstAlias = select.Tables.Count > 0 ? select.Tables[0].Alias : null;
        var alias = _context.CreateTableAlias(firstAlias ?? "s");
        var outer = new ShapedQuery(new SelectExpression([], []), query.Projection)
        {
            Cardinality = query.Cardinality,
            ThrowOnEmptyScalar = query.ThrowOnEmptyScalar,
            LastInclude = query.LastInclude,
        };

        var remapper = new PushdownRemapper(this, alias, AliasesOf(select), outer, select.GroupBy);
        outer.Projection = remapper.Visit(query.Projection)!;
        if (includedReferences is not null && query.Projection is EntityBinding source && outer.Projection is EntityBinding pushed)
        {
            CarryIncludedReferences(source, pushed, includedReferences, joined => (EntityBinding)remapper.Visit(joined)!);
        }

        outer.Identifier = query.Identifier?.Select(e => (SqlExpression)remapper.Remap(e, null)).ToList();
        var paged = select.Limit is not null || select.Offset is not null;
        var orderings = keepOrderings
            ? select.Orderings.Select(o => new OrderingExpression(remapper.Remap(o.Expression, null), o.IsAscending)).ToArray()
            : [];

        var projections = remapper.Projections;
        if (projections.Count == 0)
        {
            projections.Add(new ProjectionExpression(Sql.ApplyDefaultTypeMapping(Sql.Constant(1)), "c"));
        }

        var inner = select.WithProjections(projections).WithOrderings(paged ? select.Orderings : []).WithAlias(alias).WithTags([]);
        outer.Select = new SelectExpression([], [inner], orderings: orderings);
        return outer;
    }

    /// <summary>
    /// Copies to <paramref name="target"/> (<paramref name="source"/> read through other SQL: a derived table, or the
    /// nullable side of an outer join) the references of <paramref name="source"/> that <paramref name="node"/> includes
    /// and that are already joined, each converted by <paramref name="map"/>, and theirs in turn. Binding such a
    /// navigation on <paramref name="target"/> then reads the joined values instead of joining the table again.
    /// </summary>
    internal static void CarryIncludedReferences(EntityBinding source, EntityBinding target, IncludeNode node, Func<EntityBinding, EntityBinding> map)
    {
        foreach (var child in node.Children)
        {
            if (!child.Navigation!.IsCollection && source.JoinedReferences.TryGetValue(child.Navigation, out var joined))
            {
                var mapped = map(joined);
                target.JoinedReferences[child.Navigation] = mapped;
                CarryIncludedReferences(joined, mapped, child, map);
            }
        }
    }

    /// <summary>The aliases of the tables in a SELECT's FROM clause (including joined ones).</summary>
    internal static HashSet<string> AliasesOf(SelectExpression select)
    {
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in select.Tables)
        {
            var actual = table is JoinExpression join ? join.Table : table;
            if (actual.Alias is { } alias)
            {
                aliases.Add(alias);
            }
        }

        return aliases;
    }

    /// <summary>Remaps a projection into a derived table and collects the projected SQL values.</summary>
    private sealed class PushdownRemapper(QueryTranslator translator, string alias, HashSet<string> innerAliases, ShapedQuery owner, IReadOnlyList<SqlExpression> groupBy) : ExpressionVisitor
    {
        private readonly Dictionary<SqlExpression, ColumnExpression> _map = new(SqlExpressionKeyComparer.Instance);

        /// <summary>The names used so far. SQL Server compares names with the database's collation, usually ignoring case.</summary>
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
        private string? _nameHint;

        public List<ProjectionExpression> Projections { get; } = [];

        public ColumnExpression Remap(SqlExpression expression, string? nameHint)
        {
            if (_map.TryGetValue(expression, out var column))
            {
                return column;
            }

            expression = translator.Sql.ApplyDefaultTypeMapping(expression);
            var name = UniqueName(_names, expression is ColumnExpression c ? c.Name : nameHint ?? "c");
            Projections.Add(new ProjectionExpression(expression, name));
            column = new ColumnExpression(name, alias, expression.Type, expression.TypeMapping, SqlNullability.IsNullable(expression));
            _map[expression] = column;
            return column;
        }

        public override Expression? Visit(Expression? node)
        {
            switch (node)
            {
                case ScalarBinding scalar:
                    return new ScalarBinding(Remap(scalar.Sql, _nameHint), scalar.Type);

                case EntityBinding entity:
                {
                    var columns = new Dictionary<IProperty, SqlExpression>(ReferenceEqualityComparer.Instance);
                    foreach (var (property, sql) in entity.Columns)
                    {
                        columns[property] = Remap(sql, property.ColumnName);
                    }

                    return entity.WithColumns(columns, owner);
                }

                case ComplexBinding complex:
                {
                    var columns = new Dictionary<IProperty, SqlExpression>(ReferenceEqualityComparer.Instance);
                    foreach (var property in AllProperties(complex.ComplexType))
                    {
                        columns[property] = Remap(complex.Columns[property], property.ColumnName);
                    }

                    return new ComplexBinding(complex.ComplexProperty, columns, complex.IsNullable, complex.Type);
                }

                case CollectionBinding collection:
                {
                    var outerReferences = new OuterReferenceRemapper(this, innerAliases, groupBy);
                    var inner = collection.Inner;
                    inner.Select = (SelectExpression)outerReferences.Visit(inner.Select)!;
                    inner.Projection = outerReferences.VisitProjection(inner.Projection);
                    inner.Identifier = inner.Identifier?.Select(e => outerReferences.Visit(e)!).ToList();
                    return collection;
                }

                case GroupJoinBinding group:
                    return new GroupJoinBinding(group.InnerQuery, group.InnerKeySelector, Visit(group.OuterKey)!, group.Type);

                case GroupingBinding:
                    throw TranslationErrors.Untranslatable(node, "a group cannot be used here.");

                case NewExpression @new when @new.Members is not null:
                {
                    var arguments = new Expression[@new.Arguments.Count];
                    for (var i = 0; i < arguments.Length; i++)
                    {
                        _nameHint = @new.Members[i].Name;
                        arguments[i] = Visit(@new.Arguments[i])!;
                    }

                    _nameHint = null;
                    return @new.Update(arguments);
                }

                default:
                    return base.Visit(node);
            }
        }

        protected override MemberAssignment VisitMemberAssignment(MemberAssignment node)
        {
            _nameHint = node.Member.Name;
            var result = base.VisitMemberAssignment(node);
            _nameHint = null;
            return result;
        }

        protected override Expression VisitExtension(Expression node) => node;

        protected override Expression VisitLambda<T>(Expression<T> node) => node;
    }

    /// <summary>Remaps the columns a correlated inner query reads from the outer query into the outer derived table.</summary>
    private sealed class OuterReferenceRemapper(PushdownRemapper remapper, HashSet<string> outerAliases, IReadOnlyList<SqlExpression> groupBy) : SqlExpressionVisitor
    {
        private readonly Dictionary<string, ColumnExpression> _grouped = new(StringComparer.Ordinal);

        /// <summary>
        /// A grouped query has no values of single rows: its group keys and aggregates are read from the derived table as
        /// a whole, not the columns inside them.
        /// </summary>
        public override SqlExpression? Visit(SqlExpression? node)
        {
            if (groupBy.Count == 0 || node is null or ColumnExpression || !(IsGroupKey(node) || IsOuterAggregate(node)))
            {
                return base.Visit(node);
            }

            var text = node.ToString()!;
            if (text == node.GetType().Name)
            {
                return remapper.Remap(node, null);
            }

            if (!_grouped.TryGetValue(text, out var column))
            {
                _grouped[text] = column = remapper.Remap(node, null);
            }

            return column;
        }

        private bool IsGroupKey(SqlExpression node)
            => groupBy.Any(key => ReferenceEquals(key, node) || (key.GetType() == node.GetType() && key.Type == node.Type && SameSql(key, node)));

        private static bool SameSql(SqlExpression a, SqlExpression b)
        {
            // A node that cannot be printed prints as its type name, which says nothing about its content.
            var text = a.ToString();
            return text != a.GetType().Name && text == b.ToString();
        }

        private bool IsOuterAggregate(SqlExpression node)
        {
            if (node is not SqlFunctionExpression { Name: "COUNT" or "SUM" or "AVG" or "MIN" or "MAX" or "bool_and" or "bool_or" } function)
            {
                return false;
            }

            var finder = new OuterColumnFinder(outerAliases);
            foreach (var argument in function.Arguments ?? [])
            {
                finder.Visit(argument);
            }

            return finder.Found;
        }

        protected internal override SqlExpression VisitColumn(ColumnExpression node)
            => outerAliases.Contains(node.TableAlias) ? remapper.Remap(node, null) : node;

        public Expression VisitProjection(Expression projection) => new ProjectionSqlVisitor(this).Visit(projection)!;
    }

    private sealed class OuterColumnFinder(HashSet<string> outerAliases) : SqlExpressionVisitor
    {
        public bool Found { get; private set; }

        protected internal override SqlExpression VisitColumn(ColumnExpression node)
        {
            Found |= outerAliases.Contains(node.TableAlias);
            return node;
        }
    }

    /// <summary>Applies a SQL visitor to every SQL value inside a projection.</summary>
    internal sealed class ProjectionSqlVisitor(SqlExpressionVisitor visitor) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
        {
            switch (node)
            {
                case ScalarBinding scalar:
                    return new ScalarBinding(visitor.Visit(scalar.Sql)!, scalar.Type);
                case EntityBinding entity:
                    return entity.WithColumns(entity.Columns.ToDictionary(c => c.Key, c => visitor.Visit(c.Value)!, (IEqualityComparer<IProperty>)ReferenceEqualityComparer.Instance), entity.Owner);
                case ComplexBinding complex:
                    return new ComplexBinding(complex.ComplexProperty, complex.Columns.ToDictionary(c => c.Key, c => visitor.Visit(c.Value)!, (IEqualityComparer<IProperty>)ReferenceEqualityComparer.Instance), complex.IsNullable, complex.Type);
                case CollectionBinding collection:
                    collection.Inner.Select = (SelectExpression)visitor.Visit(collection.Inner.Select)!;
                    collection.Inner.Projection = Visit(collection.Inner.Projection)!;
                    collection.Inner.Identifier = collection.Inner.Identifier?.Select(e => visitor.Visit(e)!).ToList();
                    return collection;
                case GroupJoinBinding group:
                    return new GroupJoinBinding(group.InnerQuery, group.InnerKeySelector, Visit(group.OuterKey)!, group.Type);
                case GroupingBinding grouping:
                    return new GroupingBinding(Visit(grouping.Key)!, Visit(grouping.Element)!, grouping.Type) { HasDistinctElements = grouping.HasDistinctElements, RowMarker = visitor.Visit(grouping.RowMarker) };
                default:
                    return base.Visit(node);
            }
        }

        protected override Expression VisitExtension(Expression node) => node;

        protected override Expression VisitLambda<T>(Expression<T> node) => node;
    }

    internal static IEnumerable<IProperty> AllProperties(ITypeBase type)
    {
        foreach (var property in type.Properties)
        {
            yield return property;
        }

        foreach (var complex in type.ComplexProperties)
        {
            foreach (var property in AllProperties(complex.ComplexType))
            {
                yield return property;
            }
        }
    }

    // ------------------------------------------------------------------ projection utilities

    /// <summary>Moves every entity binding to <paramref name="owner"/> (after its tables were merged into it).</summary>
    internal static Expression ReplaceOwner(Expression projection, ShapedQuery owner) => new OwnerReplacer(owner).Visit(projection)!;

    private sealed class OwnerReplacer(ShapedQuery owner) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
            => node switch
            {
                EntityBinding entity => entity.WithOwner(owner),
                GroupingBinding grouping => new GroupingBinding(Visit(grouping.Key)!, Visit(grouping.Element)!, grouping.Type) { HasDistinctElements = grouping.HasDistinctElements, RowMarker = grouping.RowMarker },
                GroupJoinBinding group => new GroupJoinBinding(group.InnerQuery, group.InnerKeySelector, Visit(group.OuterKey)!, group.Type),
                _ => base.Visit(node),
            };

        protected override Expression VisitExtension(Expression node) => node;

        protected override Expression VisitLambda<T>(Expression<T> node) => node;
    }

    /// <summary>Copies a projection for a copy of its query: later joins to one of them do not show up in the other.</summary>
    internal static Expression CopyForOwner(Expression projection, ShapedQuery owner) => new ProjectionCopier(owner).Visit(projection)!;

    private sealed class ProjectionCopier(ShapedQuery owner) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
            => node switch
            {
                EntityBinding entity => Copy(entity),
                GroupingBinding grouping => new GroupingBinding(Visit(grouping.Key)!, Visit(grouping.Element)!, grouping.Type) { HasDistinctElements = grouping.HasDistinctElements, RowMarker = grouping.RowMarker },
                GroupJoinBinding group => new GroupJoinBinding(group.InnerQuery, group.InnerKeySelector, Visit(group.OuterKey)!, group.Type),
                CollectionBinding collection => new CollectionBinding(collection.Inner.Clone(), collection.Type, collection.ElementType, collection.Terminal),
                _ => base.Visit(node),
            };

        private EntityBinding Copy(EntityBinding entity)
        {
            var copy = new EntityBinding(entity.EntityType, entity.Columns, entity.IsNullable, owner) { Includes = entity.Includes };
            foreach (var (navigation, joined) in entity.JoinedReferences)
            {
                copy.JoinedReferences[navigation] = Copy(joined);
            }

            return copy;
        }

        protected override Expression VisitExtension(Expression node) => node;

        protected override Expression VisitLambda<T>(Expression<T> node) => node;
    }

    /// <summary>
    /// Marks every SQL value of a projection as nullable (the right side of a LEFT JOIN). When a marker column tells whether
    /// the row exists (<paramref name="hasMarker"/>), a required complex value of only NULLs still is a value, not null.
    /// </summary>
    internal static Expression MakeNullable(Expression projection, bool hasMarker = false) => new NullableMaker(hasMarker).Visit(projection)!;

    private sealed class NullableMaker(bool hasMarker) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
            => node switch
            {
                ConditionalExpression when !hasMarker && IsOptionalElement(node, out _) => new NullableMaker(hasMarker: true).Visit(node),
                ScalarBinding scalar => new ScalarBinding(Nullable(scalar.Sql), scalar.Type),
                EntityBinding entity => new EntityBinding(entity.EntityType, entity.Columns.ToDictionary(c => c.Key, c => Nullable(c.Value), (IEqualityComparer<IProperty>)ReferenceEqualityComparer.Instance), isNullable: true, entity.Owner)
                {
                    Includes = entity.Includes,
                },
                ComplexBinding complex => new ComplexBinding(complex.ComplexProperty, complex.Columns.ToDictionary(c => c.Key, c => Nullable(c.Value), (IEqualityComparer<IProperty>)ReferenceEqualityComparer.Instance), isNullable: !hasMarker || complex.IsNullable, complex.Type),
                _ => base.Visit(node),
            };

        private static SqlExpression Nullable(SqlExpression sql) => sql is ColumnExpression column && !column.IsNullable ? column.WithNullability(true) : sql;

        protected override Expression VisitExtension(Expression node) => node;

        protected override Expression VisitLambda<T>(Expression<T> node) => node;
    }

    /// <summary>Whether a projection loads collections (collection projections or collection Includes).</summary>
    internal static bool HasCollections(Expression projection)
    {
        var finder = new CollectionFinder();
        finder.Visit(projection);
        return finder.Found;
    }

    private sealed class CollectionFinder : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            switch (node)
            {
                case CollectionBinding:
                    Found = true;
                    return node;
                case EntityBinding entity:
                    Found |= entity.Includes.CountCollections() > 0;
                    return node;
                default:
                    return base.Visit(node);
            }
        }

        protected override Expression VisitExtension(Expression node) => node;

        protected override Expression VisitLambda<T>(Expression<T> node) => node;
    }

    /// <summary>
    /// The SQL values of a projection made only of scalars, entities, complex values and anonymous/DTO types, in a
    /// deterministic order (used for DISTINCT, set operations and composite keys).
    /// </summary>
    internal List<(SqlExpression Sql, string Name)> Flatten(Expression projection, Expression origin, bool forDistinct = false)
    {
        var result = new List<(SqlExpression, string)>();
        Collect(projection, null);
        return result;

        void Collect(Expression node, string? name)
        {
            switch (node)
            {
                case ScalarBinding scalar:
                    result.Add((scalar.Sql, scalar.Sql is ColumnExpression column ? column.Name : name ?? "c"));
                    break;
                case EntityBinding entity:
                    foreach (var property in entity.EntityType.ColumnProperties)
                    {
                        result.Add((entity.Columns[property], property.ColumnName));
                    }

                    break;
                case ComplexBinding complex:
                    foreach (var property in AllProperties(complex.ComplexType))
                    {
                        result.Add((complex.Columns[property], property.ColumnName));
                    }

                    break;
                case NewExpression @new:
                    for (var i = 0; i < @new.Arguments.Count; i++)
                    {
                        Collect(@new.Arguments[i], @new.Members?[i].Name);
                    }

                    break;
                case MemberInitExpression init:
                    Collect(init.NewExpression, null);
                    foreach (var binding in init.Bindings)
                    {
                        if (binding is not MemberAssignment assignment)
                        {
                            throw TranslationErrors.Untranslatable(origin, "only member assignments are supported in this projection.");
                        }

                        Collect(assignment.Expression, assignment.Member.Name);
                    }

                    break;
                case UnaryExpression { NodeType: ExpressionType.Convert } convert:
                    Collect(convert.Operand, name);
                    break;
                case ConditionalExpression optional when IsOptionalElement(optional, out _):
                    Collect(optional.Test, "m");
                    Collect(optional.IfTrue, name);
                    break;
                case ConstantExpression or QueryParameterExpression when !forDistinct:
                    break;
                case ConstantExpression or QueryParameterExpression:
                    result.Add((TranslateSql(node), name ?? "c"));
                    break;
                default:
                    ThrowIfUnknownMember(node);
                    throw TranslationErrors.Untranslatable(
                        origin,
                        "this projection contains values computed on the client or collections, which cannot be used here.",
                        "Use only columns, entities and anonymous types before this operator.");
            }
        }
    }

    /// <summary>
    /// Rebuilds a projection flattened by <see cref="Flatten"/> over new columns (in the same order).
    /// <paramref name="other"/> is the second operand of a union: what is missing there can be missing in the result.
    /// </summary>
    private static Expression RemapFlattened(Expression projection, IReadOnlyList<SqlExpression> columns, ShapedQuery owner, Expression? other = null)
    {
        var index = 0;
        var optional = other is null ? null : OptionalValueFinder.Find(other);
        var next = 0;
        return Rebuild(projection);

        // The second operand has its values in the same places (Flatten checked the shapes).
        bool IsOptionalInOther() => optional is not null && next < optional.Count && optional[next++];

        Expression Rebuild(Expression node)
        {
            switch (node)
            {
                case ScalarBinding scalar:
                    return new ScalarBinding(columns[index++], scalar.Type);
                case EntityBinding entity:
                {
                    var map = new Dictionary<IProperty, SqlExpression>(ReferenceEqualityComparer.Instance);
                    foreach (var property in entity.EntityType.ColumnProperties)
                    {
                        map[property] = columns[index++];
                    }

                    return new EntityBinding(entity.EntityType, map, IsOptionalInOther() || entity.IsNullable, owner) { Includes = entity.Includes };
                }

                case ComplexBinding complex:
                {
                    var map = new Dictionary<IProperty, SqlExpression>(ReferenceEqualityComparer.Instance);
                    foreach (var property in AllProperties(complex.ComplexType))
                    {
                        map[property] = columns[index++];
                    }

                    return new ComplexBinding(complex.ComplexProperty, map, IsOptionalInOther() || complex.IsNullable, complex.Type);
                }

                case NewExpression @new:
                    return @new.Update(@new.Arguments.Select(Rebuild).ToArray());
                case MemberInitExpression init:
                {
                    var @new = (NewExpression)Rebuild(init.NewExpression);
                    return init.Update(@new, init.Bindings.Select(b => (MemberBinding)((MemberAssignment)b).Update(Rebuild(((MemberAssignment)b).Expression))).ToArray());
                }

                case UnaryExpression { NodeType: ExpressionType.Convert } convert:
                    return convert.Update(Rebuild(convert.Operand));
                case ConditionalExpression optional:
                    return optional.Update(Rebuild(optional.Test), Rebuild(optional.IfTrue), optional.IfFalse);
                case ConstantExpression or QueryParameterExpression:
                    // Flatten(forDistinct: true) made the value a column: each branch of a set operation has its own.
                    return new ScalarBinding(columns[index++], node.Type);
                default:
                    throw new InvalidOperationException("EF Micro: unexpected projection node.");
            }
        }
    }

    /// <summary>Whether each entity and complex value of a projection can be missing, in the order of <see cref="Flatten"/>.</summary>
    private sealed class OptionalValueFinder : ExpressionVisitor
    {
        private readonly List<bool> _optional = [];

        public static List<bool> Find(Expression projection)
        {
            var finder = new OptionalValueFinder();
            finder.Visit(projection);
            return finder._optional;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is EntityBinding { IsNullable: var missingEntity })
            {
                _optional.Add(missingEntity);
            }
            else if (node is ComplexBinding { IsNullable: var missingValue })
            {
                _optional.Add(missingValue);
            }

            return node;
        }
    }

    /// <summary>The SQL values of an ordering or grouping key (a scalar, or the members of an anonymous type).</summary>
    private IEnumerable<SqlExpression> FlattenKey(Expression key, Expression origin)
    {
        if (key is ScalarBinding scalar)
        {
            return [scalar.Sql];
        }

        if (key is EntityBinding { EntityType.IsKeyless: false } entity)
        {
            return entity.KeyColumns;
        }

        if (key is EntityBinding or GroupingBinding or CollectionBinding)
        {
            throw TranslationErrors.Untranslatable(origin, "a whole entity cannot be used as a key.", "Use its properties, e.g. OrderBy(o => o.Customer.Name).");
        }

        ThrowIfUnknownObject(key, origin);
        try
        {
            using var attempt = TranslationErrors.Attempt();
            return Flatten(key, origin).Select(p => p.Sql).ToList();
        }
        catch (InvalidOperationException e) when (e is not QueryInternalException)
        {
            return [TranslateSql(key)];
        }
    }
}

/// <summary>Compares SQL values for de-duplication: columns by table alias and name, everything else by reference.</summary>
internal sealed class SqlExpressionKeyComparer : IEqualityComparer<SqlExpression>
{
    public static readonly SqlExpressionKeyComparer Instance = new();

    public bool Equals(SqlExpression? x, SqlExpression? y)
        => ReferenceEquals(x, y)
           || (x is ColumnExpression a && y is ColumnExpression b && a.TableAlias == b.TableAlias && a.Name == b.Name);

    public int GetHashCode(SqlExpression obj)
        => obj is ColumnExpression column
            ? HashCode.Combine(column.TableAlias, column.Name)
            : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
}
