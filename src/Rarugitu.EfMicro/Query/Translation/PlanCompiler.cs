using System.Data.Common;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Execution;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Turns a translated <see cref="ShapedQuery"/> into a <see cref="QueryPlan"/>: applies Include (REL-3), joins
/// collections (single query, or one statement each with AsSplitQuery, REL-5a), assigns column ordinals, and compiles
/// the shapers once per plan (expression trees compiled, or interpreted where dynamic code is unavailable).
/// </summary>
internal sealed class PlanCompiler
{
    private static readonly ParameterExpression ContextParameter = Expression.Parameter(typeof(ShaperContext), "context");
    private static readonly ParameterExpression ReaderParameter = Expression.Parameter(typeof(DbDataReader), "reader");

    private readonly QueryTranslator _translator;
    private readonly QueryCompilationContext _context;
    private readonly bool _split;
    private readonly List<Statement> _statements = [];
    private readonly List<CollectionNode?> _nodes = [];
    private int _includeCollections;

    public PlanCompiler(QueryTranslator translator)
    {
        _translator = translator;
        _context = translator.Context;
        _split = _context.SplitQuery ?? false;
    }

    private SqlExpressionFactory Sql => _context.SqlFactory;

    public QueryPlan Compile(ShapedQuery root)
    {
        if (root.IsGrouping)
        {
            throw TranslationErrors.Untranslatable(
                root.Projection,
                "GroupBy must be followed by an aggregate projection; groups cannot be returned.",
                "Use GroupBy(...).Select(g => new { g.Key, Count = g.Count() }), or load the rows with ToListAsync() and group them on the client.");
        }

        var hasCollections = QueryTranslator.HasCollections(root.Projection);
        if (hasCollections)
        {
            if ((root.Select.Limit is not null || root.Select.Offset is not null) && root.Identifier is not null)
            {
                // The page must be the same rows every time it is evaluated (once per split statement, REL-5a): the key
                // breaks ties of a partial ordering, or orders an unordered Take.
                root.Select = root.Select.WithOrderings(AppendOrderings(root.Select.Orderings, [], root.Identifier));
            }

            if (root.Select.Limit is not null || root.Select.Offset is not null || root.Select.IsDistinct || root.Select.GroupBy.Count > 0)
            {
                root = _translator.Pushdown(root);
            }

            if (root.Identifier is null)
            {
                throw TranslationErrors.Untranslatable(
                    root.Projection,
                    "collections can only be loaded for results that have keys (keyless entities and Concat results have none).",
                    "Load the collections with a separate query.");
            }

            root.Select = root.Select.WithOrderings(AppendOrderings(root.Select.Orderings, [], root.Identifier));
        }

        var statement = AddStatement(root);
        var level = new Level(statement, root.Identifier);
        // Min/Max/Average over no rows return NULL: read it as such and let the executor throw "no elements".
        var body = root is { Cardinality: ResultCardinality.Scalar, ThrowOnEmptyScalar: true, Projection: ScalarBinding scalar }
            ? ReadScalar(scalar, level, null, allowNull: true)
            : Build(root.Projection, level);
        var rootKeyOrdinals = hasCollections && !_split ? root.Identifier!.Select(e => statement.Ordinal(e)).ToArray() : [];
        if (RootEntity(body) is { References.Count: 0, Collections.Count: 0, IsNullable: false } rootEntity && _nodes.Count == 0
            && root.Select is { Tables: [TableExpression], GroupBy.Count: 0 } && !rootEntity.EntityType.IsView)
        {
            // Each row is a different row of the entity's own table, so its key is unique in the result: no identity
            // map is needed (REL-4 still holds trivially).
            rootEntity.ResolveIdentity = false;
        }

        var shaper = CompileShaper(body);

        var provider = _context.Provider;
        var statements = new StatementPlan[_statements.Count];
        for (var i = 0; i < statements.Length; i++)
        {
            var current = _statements[i];
            var select = current.Query.Select.WithProjections(current.Projections).WithAlias(null);
            if (i == 0 && _context.Tags.Count > 0)
            {
                select = select.WithTags(_context.Tags.ToArray());
            }

            select = (SelectExpression)new TypeMappingFinalizer(Sql).Visit(select)!;
            statements[i] = new StatementPlan((SelectExpression)provider.PostProcess(select), provider);
        }

        var nodes = _nodes.Select(n => n!).ToArray();
        return new QueryPlan
        {
            Statements = statements,
            Shaper = shaper,
            Nodes = nodes,
            Mode = !hasCollections ? ShapingMode.Simple : _split ? ShapingMode.Split : ShapingMode.SingleQueryCollections,
            RootKeyOrdinals = rootKeyOrdinals,
            Cardinality = root.Cardinality,
            ThrowOnEmptyScalar = root.ThrowOnEmptyScalar,
            ElementType = root.ElementType,
            RuntimeParameters = _context.RuntimeParameters.Values.ToArray(),
            WarnMultipleCollections = !_split && _includeCollections >= 2,
            WarningQuery = !_split && _includeCollections >= 2 ? root.Projection : null,
        };
    }

    // ------------------------------------------------------------------ shaper building

    private Expression Build(Expression projection, Level level) => new ShaperBuilder(this, level).Visit(projection)!;

    private sealed class ShaperBuilder(PlanCompiler compiler, Level level) : ExpressionVisitor
    {
        private string? _nameHint;

        public override Expression? Visit(Expression? node)
        {
            switch (node)
            {
                case ScalarBinding scalar:
                    return compiler.ReadScalar(scalar, level, _nameHint);
                case EntityBinding entity:
                    return Expression.Convert(
                        Expression.Call(ShaperRuntime.EntityMethod, ContextParameter, ReaderParameter, Expression.Constant(compiler.BuildEntity(entity, entity.Includes, level))),
                        entity.Type);
                case ComplexBinding complex:
                    return Expression.Convert(
                        Expression.Call(ShaperRuntime.ComplexMethod, ReaderParameter, Expression.Constant(compiler.BuildComplex(complex, level))),
                        complex.Type);
                case CollectionBinding collection:
                    return Expression.Convert(
                        Expression.Call(ShaperRuntime.StartCollectionMethod, ContextParameter, ReaderParameter, Expression.Constant(compiler.BuildCollection(collection, level))),
                        collection.Type);
                case QueryParameterExpression parameter:
                    return Expression.Convert(Expression.Call(ShaperRuntime.ParameterMethod, ContextParameter, Expression.Constant(parameter.Name)), parameter.Type);
                case GroupingBinding:
                    throw TranslationErrors.Untranslatable(
                        node,
                        "groups cannot be returned from a query.",
                        "Project aggregates: GroupBy(...).Select(g => new { g.Key, Count = g.Count() }).");
                case BindingExpression:
                    throw TranslationErrors.Untranslatable(node, "this value cannot be returned from a query.");
                case NewExpression { Members: not null } @new:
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
    }

    private Expression ReadScalar(ScalarBinding scalar, Level level, string? nameHint, bool allowNull = false)
    {
        var sql = Sql.ApplyDefaultTypeMapping(scalar.Sql);
        if (_context.Provider.SupportsBooleanPredicatesInProjection && sql.Type == typeof(bool) && IsCondition(sql) && SqlNullability.IsNullable(sql))
        {
            // A comparison with NULL is unknown; C# results are false.
            sql = Sql.Function("COALESCE", [sql, new SqlConstantExpression(false, typeof(bool), Sql.BoolTypeMapping)], typeof(bool), Sql.BoolTypeMapping, isNullable: false);
        }

        var ordinal = level.Statement.Ordinal(sql, nameHint);
        var mapping = sql.TypeMapping
                      ?? throw TranslationErrors.Untranslatable(scalar, $"there is no store type for values of type '{scalar.Type.Name}'.");
        var type = scalar.Type;
        var target = Nullable.GetUnderlyingType(type) ?? type;
        if (allowNull)
        {
            return Expression.Call(ShaperRuntime.ReadMethod, ReaderParameter, Expression.Constant(ordinal), Expression.Constant(mapping, typeof(Storage.TypeMapping)), Expression.Constant(target, typeof(Type)));
        }

        var nonNullable = type.IsValueType && Nullable.GetUnderlyingType(type) is null;
        var description = sql is ColumnExpression column ? $"the column '{column.Name}'" : nameHint is null ? "a computed value" : $"'{nameHint}'";
        if (ShaperRuntime.TypedGetter(mapping, target) is { } getter)
        {
            // reader.IsDBNull(n) ? default/throw : reader.GetX(n): no boxing, same values and errors as ShaperRuntime.Read.
            var ordinalConstant = Expression.Constant(ordinal);
            Expression read = Expression.Call(ReaderParameter, getter, ordinalConstant);
            if (read.Type != target)
            {
                read = Expression.Convert(read, target);
            }

            return Expression.Condition(
                Expression.Call(ReaderParameter, ShaperRuntime.IsDBNullMethod, ordinalConstant),
                nonNullable
                    ? Expression.Throw(Expression.Call(ShaperRuntime.NullResultMethod, Expression.Constant(description), Expression.Constant(target, typeof(Type))), type)
                    : Expression.Default(type),
                read.Type == type ? read : Expression.Convert(read, type));
        }

        if (nonNullable)
        {
            return Expression.Convert(
                Expression.Call(ShaperRuntime.ReadNotNullMethod, ReaderParameter, Expression.Constant(ordinal), Expression.Constant(mapping, typeof(Storage.TypeMapping)), Expression.Constant(target, typeof(Type)), Expression.Constant(description)),
                type);
        }

        return Expression.Convert(
            Expression.Call(ShaperRuntime.ReadMethod, ReaderParameter, Expression.Constant(ordinal), Expression.Constant(mapping, typeof(Storage.TypeMapping)), Expression.Constant(target, typeof(Type))),
            type);
    }

    private static bool IsCondition(SqlExpression sql)
        => sql is SqlBinaryExpression { IsCondition: true } or SqlUnaryExpression { IsCondition: true } or SqlUnaryExpression { OperatorType: SqlUnaryOperator.Not }
            or LikeExpression or InExpression or ExistsExpression;

    private EntityShaperInfo BuildEntity(EntityBinding entity, IncludeNode includes, Level level)
    {
        entity = entity.WithOwner(level.Statement.Query);
        var entityType = entity.EntityType;
        var properties = entityType.ColumnProperties;
        var ordinals = new int[properties.Count];
        for (var i = 0; i < ordinals.Length; i++)
        {
            ordinals[i] = level.Statement.Ordinal(entity.Columns[properties[i]], properties[i].ColumnName);
        }

        var keyOrdinals = entityType.PrimaryKey?.Properties.Select(p => level.Statement.Ordinal(entity.Columns[p], p.ColumnName)).ToArray() ?? [];
        var info = new EntityShaperInfo(entityType, new EntityMaterializer(entityType, properties, ordinals), keyOrdinals, entity.IsNullable);
        foreach (var child in includes.Children)
        {
            var navigation = child.Navigation!;
            if (navigation.IsCollection)
            {
                info.Collections.Add((navigation, BuildIncludeCollection(entity, child, level)));
            }
            else
            {
                var target = _translator.BindReferenceNavigation(entity, navigation);
                info.References.Add((navigation, BuildEntity(target, child, level)));
            }
        }

        return info;
    }

    private EntityMaterializer BuildComplex(ComplexBinding complex, Level level)
    {
        var properties = QueryTranslator.AllProperties(complex.ComplexType).ToList();
        var ordinals = properties.Select(p => level.Statement.Ordinal(complex.Columns[p], p.ColumnName)).ToArray();
        return new EntityMaterializer(complex.ComplexType, properties, ordinals, complex.IsNullable);
    }

    private int BuildIncludeCollection(EntityBinding parent, IncludeNode include, Level level)
    {
        if (level.Identifier is null)
        {
            throw new InvalidOperationException(
                $"EF Micro: the collection '{include.Navigation!.DeclaringEntityType.DisplayName}.{include.Navigation.Name}' cannot be included because the query results have no key.");
        }

        _includeCollections++;
        var inner = _translator.CreateIncludeQuery(parent, include);
        var (childLevel, projection, _) = JoinCollection(level, inner, needsMarker: false);
        var index = _nodes.Count;
        _nodes.Add(null);
        var node = new CollectionNode
        {
            Index = index,
            Statement = childLevel.Statement.Index,
            RegisterKeyOrdinals = level.Identifier.Select(e => level.Statement.Ordinal(e)).ToArray(),
            LookupKeyOrdinals = level.Identifier.Select(e => childLevel.Statement.Ordinal(e)).ToArray(),
            ChildKeyOrdinals = [],
            Navigation = include.Navigation,
        };
        _nodes[index] = node;
        var info = BuildEntity((EntityBinding)projection, include, childLevel);
        node.Element = (context, reader) => ShaperRuntime.Entity(context, reader, info);
        return index;
    }

    private int BuildCollection(CollectionBinding collection, Level level)
    {
        if (level.Identifier is null)
        {
            throw TranslationErrors.Untranslatable(collection, "a collection can only be projected for results that have keys.");
        }

        var inner = collection.Inner;
        if (inner.Identifier is null)
        {
            throw TranslationErrors.Untranslatable(
                collection,
                "the elements of this collection cannot be identified (keyless entities or Concat).",
                "Project collections of entities with keys.");
        }

        if (!IsSupportedCollectionType(collection.Type))
        {
            throw TranslationErrors.Untranslatable(
                collection,
                $"collections of type '{collection.Type.Name}' are not supported in projections.",
                "End the collection with ToList() or ToHashSet().");
        }

        var (childLevel, projection, marker) = JoinCollection(level, inner, needsMarker: true);
        var index = _nodes.Count;
        _nodes.Add(null);
        var childIdentifier = childLevel.Identifier!.Skip(level.Identifier.Count).ToList();
        var node = new CollectionNode
        {
            Index = index,
            Statement = childLevel.Statement.Index,
            RegisterKeyOrdinals = level.Identifier.Select(e => level.Statement.Ordinal(e)).ToArray(),
            LookupKeyOrdinals = level.Identifier.Select(e => childLevel.Statement.Ordinal(e)).ToArray(),
            ChildKeyOrdinals = childIdentifier.Select(e => childLevel.Statement.Ordinal(e)).ToArray(),
            MarkerOrdinal = marker is null ? -1 : childLevel.Statement.Ordinal(marker),
            Collection = CollectionFactory.For(collection.Type, collection.ElementType),
        };
        _nodes[index] = node;
        node.Element = CompileShaper(Build(projection, childLevel));
        return index;
    }

    private static bool IsSupportedCollectionType(Type type)
    {
        if (!type.IsGenericType)
        {
            return false;
        }

        var definition = type.GetGenericTypeDefinition();
        return definition == typeof(List<>) || definition == typeof(IList<>) || definition == typeof(ICollection<>) || definition == typeof(IEnumerable<>)
               || definition == typeof(IReadOnlyList<>) || definition == typeof(IReadOnlyCollection<>) || definition == typeof(HashSet<>)
               || definition == typeof(ISet<>) || definition == typeof(IReadOnlySet<>);
    }

    /// <summary>
    /// Joins a collection's query to its parent level: a LEFT JOIN (or OUTER APPLY for paged/complex inner queries) in a
    /// single query, or a new statement with an INNER JOIN (CROSS APPLY) of the parent's query with AsSplitQuery.
    /// Rows are ordered by the parent's orderings and identifier, then the collection's orderings and identifier.
    /// With <paramref name="needsMarker"/> (collection projections in a single query) it also returns a value that is
    /// NULL only on a row without an element: the element identifier can't tell, as it may hold NULLs (Q-3).
    /// </summary>
    private (Level Level, Expression Projection, SqlExpression? Marker) JoinCollection(Level parent, ShapedQuery inner, bool needsMarker)
    {
        Statement statement;
        if (_split)
        {
            var copy = new ShapedQuery(parent.Statement.Query.Select.WithProjections([]).WithTags([]), Expression.Empty());
            statement = AddStatement(copy);
        }
        else
        {
            statement = parent.Statement;
        }

        var target = statement.Query;
        var select = inner.Select;
        var simple = select.Tables.Count >= 1 && select.Tables[0] is TableExpression && select.Predicate is not null
                     && select.Tables.Skip(1).All(t => t is JoinExpression { JoinType: JoinType.Left })
                     && select.Limit is null && select.Offset is null && !select.IsDistinct && select.GroupBy.Count == 0
                     && !ReferencesJoinedTables(select);
        needsMarker &= !_split;
        SqlExpression? marker = null;
        if (simple && needsMarker)
        {
            // The key of the joined table (part of the identifier) is NULL only when no row was joined. Without one,
            // the query is joined as a derived table with a constant marker.
            var alias = select.Tables[0].Alias;
            marker = inner.Identifier!.FirstOrDefault(e => e is ColumnExpression column && column.TableAlias == alias);
            simple = marker is not null;
        }

        List<TableExpressionBase> tables = [.. target.Select.Tables];
        IReadOnlyList<OrderingExpression> innerOrderings;
        List<SqlExpression> innerIdentifier;
        Expression projection;
        if (simple)
        {
            tables.Add(new JoinExpression(_split ? JoinType.Inner : JoinType.Left, select.Tables[0], select.Predicate));
            tables.AddRange(select.Tables.Skip(1));
            innerOrderings = select.Orderings;
            innerIdentifier = inner.Identifier!;
            projection = QueryTranslator.ReplaceOwner(inner.Projection, target);
        }
        else
        {
            var pushed = _translator.Pushdown(inner);
            var derived = (SelectExpression)pushed.Select.Tables[0];
            if (needsMarker)
            {
                var constant = Sql.ApplyDefaultTypeMapping(Sql.Constant(1));
                var names = derived.Projections.Select(p => p.Alias).ToHashSet(StringComparer.Ordinal);
                var name = "m";
                for (var i = 0; !names.Add(name); i++)
                {
                    name = "m" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                derived = derived.WithProjections([.. derived.Projections, new ProjectionExpression(constant, name)]);
                marker = new ColumnExpression(name, derived.Alias!, constant.Type, constant.TypeMapping, isNullable: false);
            }

            tables.Add(new JoinExpression(_split ? JoinType.CrossApply : JoinType.OuterApply, derived, null));
            innerOrderings = pushed.Select.Orderings;
            innerIdentifier = pushed.Identifier!;
            projection = QueryTranslator.ReplaceOwner(pushed.Projection, target);
        }

        if (!_split)
        {
            projection = QueryTranslator.MakeNullable(projection);
        }

        target.Select = target.Select.WithTables(tables).WithOrderings(AppendOrderings(target.Select.Orderings, innerOrderings, innerIdentifier));
        return (new Level(statement, [.. parent.Identifier!, .. innerIdentifier]), projection, marker);
    }

    /// <summary>
    /// Whether the WHERE clause of a collection's query reads a table it joins (a reference navigation in a filter, Q-10).
    /// The simple form moves that clause into the ON clause of the collection's first table, before those joins, so such
    /// a query is joined as a derived table instead.
    /// </summary>
    private static bool ReferencesJoinedTables(SelectExpression select)
    {
        if (select.Tables.Count < 2 || select.Predicate is null)
        {
            return false;
        }

        var joined = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in select.Tables.Skip(1))
        {
            if ((table is JoinExpression join ? join.Table : table).Alias is { } alias)
            {
                joined.Add(alias);
            }
        }

        var finder = new TableReferenceFinder(joined);
        finder.Visit(select.Predicate);
        return finder.Found;
    }

    private sealed class TableReferenceFinder(HashSet<string> aliases) : SqlExpressionVisitor
    {
        public bool Found { get; private set; }

        protected internal override SqlExpression VisitColumn(ColumnExpression node)
        {
            Found |= aliases.Contains(node.TableAlias);
            return node;
        }
    }

    private static List<OrderingExpression> AppendOrderings(IReadOnlyList<OrderingExpression> existing, IReadOnlyList<OrderingExpression> orderings, IEnumerable<SqlExpression> identifier)
    {
        var result = new List<OrderingExpression>(existing);
        var seen = new HashSet<SqlExpression>(existing.Select(o => o.Expression), SqlExpressionKeyComparer.Instance);
        foreach (var ordering in orderings)
        {
            if (seen.Add(ordering.Expression))
            {
                result.Add(ordering);
            }
        }

        foreach (var expression in identifier)
        {
            if (seen.Add(expression))
            {
                result.Add(new OrderingExpression(expression, isAscending: true));
            }
        }

        return result;
    }

    private Statement AddStatement(ShapedQuery query)
    {
        var statement = new Statement(_statements.Count, query, this);
        _statements.Add(statement);
        return statement;
    }

    /// <summary>The entity a shaper consists of, when the shaper only shapes one entity.</summary>
    private static EntityShaperInfo? RootEntity(Expression body)
        => body is UnaryExpression { NodeType: ExpressionType.Convert, Operand: MethodCallExpression call } && call.Method == ShaperRuntime.EntityMethod
           && call.Arguments[2] is ConstantExpression { Value: EntityShaperInfo info }
            ? info
            : null;

    private static Func<ShaperContext, DbDataReader, object?> CompileShaper(Expression body)
    {
        // Common shapes skip expression compilation entirely.
        if (RootEntity(body) is { } info)
        {
            return (context, reader) => ShaperRuntime.Entity(context, reader, info);
        }

        var lambda = Expression.Lambda<Func<ShaperContext, DbDataReader, object?>>(
            body.Type == typeof(object) ? body : Expression.Convert(body, typeof(object)),
            ContextParameter,
            ReaderParameter);
        return lambda.Compile(preferInterpretation: !RuntimeFeature.IsDynamicCodeCompiled);
    }

    /// <summary>A SQL statement of the plan being built and its projection list.</summary>
    private sealed class Statement(int index, ShapedQuery query, PlanCompiler compiler)
    {
        private readonly Dictionary<SqlExpression, int> _ordinals = new(SqlExpressionKeyComparer.Instance);

        public int Index { get; } = index;

        public ShapedQuery Query { get; } = query;

        public List<ProjectionExpression> Projections { get; } = [];

        public int Ordinal(SqlExpression expression, string? nameHint = null)
        {
            if (_ordinals.TryGetValue(expression, out var ordinal))
            {
                return ordinal;
            }

            var original = expression;
            expression = compiler.Sql.ApplyDefaultTypeMapping(expression);
            if (!ReferenceEquals(original, expression) && _ordinals.TryGetValue(expression, out ordinal))
            {
                _ordinals[original] = ordinal;
                return ordinal;
            }

            ordinal = Projections.Count;
            _ordinals[original] = ordinal;
            var alias = expression is ColumnExpression column ? column.Name : nameHint ?? string.Empty;
            Projections.Add(new ProjectionExpression(expression, alias));
            _ordinals[expression] = ordinal;
            return ordinal;
        }
    }

    /// <summary>A level of the result (the root, or the elements of a collection): its statement and row identifier.</summary>
    private sealed record Level(Statement Statement, List<SqlExpression>? Identifier);
}
