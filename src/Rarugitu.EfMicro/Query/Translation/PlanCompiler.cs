using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Execution;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Turns a translated <see cref="ShapedQuery"/> into a <see cref="QueryPlan"/>: applies Include (REL-3), joins
/// collections (single query, or one statement each with AsSplitQuery, REL-5a), assigns column ordinals, and compiles
/// the shapers once per plan (expression trees compiled, or interpreted where dynamic code is unavailable). The shapers
/// hold the final projection, so this is where the plan learns which code it runs on the client (QRY-8).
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
    private readonly List<Expression> _clientCode = [];

    // The same in delegates that the projection creates, unless client code around them is noted instead.
    private readonly List<Expression> _delegateCode = [];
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
                root = _translator.Pushdown(root, includedReferences: (root.Projection as EntityBinding)?.Includes);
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
        else if (!root.CanAddJoins && _translator.IncludesFilteredRequiredReference(root.Projection))
        {
            // An included required reference to a filtered entity is an INNER JOIN that drops rows (Q-8): after
            // Skip/Take it applies to the page's rows, so the page is taken first. A reference the query already
            // joined (for a filter, before the page) is read from the page's rows instead of being joined again.
            root = _translator.Pushdown(root, includedReferences: (root.Projection as EntityBinding)?.Includes);
        }

        var statement = AddStatement(root);
        var level = new Level(statement, root.Identifier);
        Expression body;
        Func<ShaperContext, object?[], object?>? finish = null;
        if (hasCollections && NeedsDeferral(root.Projection))
        {
            // Client code reads collections that later rows fill: run it once the whole result was read (QRY-8).
            (body, finish) = BuildDeferred(root.Projection, level);
        }
        else
        {
            // Min/Max/Average over no rows return NULL: read it as such and let the executor throw "no elements".
            body = root is { Cardinality: ResultCardinality.Scalar, ThrowOnEmptyScalar: true, Projection: ScalarBinding scalar }
                ? ReadScalar(scalar, level, null, allowNull: true)
                : Build(root.Projection, level);
        }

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
        var constants = new ConstantParameterizer(_context);
        for (var i = 0; i < statements.Length; i++)
        {
            var current = _statements[i];
            var select = current.Query.Select.WithProjections(current.Projections).WithAlias(null);
            if (i == 0 && _context.Tags.Count > 0)
            {
                select = select.WithTags(_context.Tags.ToArray());
            }

            select = (SelectExpression)new TypeMappingFinalizer(Sql).Visit(select)!;
            statements[i] = new StatementPlan((SelectExpression)constants.Visit(provider.PostProcess(select)), provider)
            {
                Tags = i == 0 ? TagPrefix.Create(_context.TagParameters) : null,
            };
        }

        var nodes = _nodes.Select(n => n!).ToArray();

        // REL-5: two or more collection Includes in one statement, unless AsSingleQuery() asked for it deliberately.
        var warn = _context.SplitQuery is null && _includeCollections >= 2;
        return new QueryPlan
        {
            Statements = statements,
            Shaper = shaper,
            Finish = finish,
            Nodes = nodes,
            Mode = !hasCollections ? ShapingMode.Simple : _split ? ShapingMode.Split : ShapingMode.SingleQueryCollections,
            RootKeyOrdinals = rootKeyOrdinals,
            Cardinality = root.Cardinality,
            ThrowOnEmptyScalar = root.ThrowOnEmptyScalar,
            ElementType = root.ElementType,
            RuntimeParameters = _context.RuntimeParameters.Values.ToArray(),
            WarnMultipleCollections = warn,
            WarningQuery = warn ? root.Projection : null,
            ClientEvaluation = _clientCode.Count + _delegateCode.Count == 0 ? null : CreateClientEvaluation(),
        };
    }

    private ClientEvaluation CreateClientEvaluation()
    {
        List<Expression> clientCode = [.. _clientCode, .. _delegateCode];
        var code = clientCode.Select(ExpressionPrinter.PrintForLog).Distinct(StringComparer.Ordinal).ToList();
        var codeWithValues = clientCode.Select(c => ExpressionPrinter.Print(c)).Distinct(StringComparer.Ordinal).ToList();
        var reason = _clientCode.Count > 0 ? _translator.UntranslatableReason(_clientCode[0]) : "it is in a delegate, which runs in C#.";
        return new ClientEvaluation(
            string.Join(", ", code.Select(c => $"'{c}'")),
            TranslationErrors.ClientEvaluationNotAllowed(code, reason),
            TranslationErrors.ClientEvaluationNotAllowed(codeWithValues, reason),
            _context.AllowClientEvaluation);
    }

    /// <summary>
    /// Whether a node of the final projection computes a value on the client (QRY-8). Nodes that only give the loaded
    /// values their shape do not: creating objects, tuples and collections, copying a collection (<c>ToList()</c>),
    /// choosing between values (<c>?:</c>, <c>??</c>) and casts.
    /// </summary>
    private static bool IsClientCode(Expression node)
        => node switch
        {
            BindingExpression or QueryParameterExpression or ConstantExpression or DefaultExpression or ParameterExpression or LambdaExpression => false,
            NewExpression or MemberInitExpression or ListInitExpression or NewArrayExpression or ConditionalExpression => false,
            BinaryExpression { NodeType: ExpressionType.Coalesce, Conversion: null } => false,
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs or ExpressionType.Quote, Method: null } => false,
            MethodCallExpression call => !QueryTranslator.CopiesCollection(call) && !CreatesTuple(call.Method),
            _ => true,
        };

    /// <summary>An expression tree cannot contain <c>(a, b)</c>, so queries call <c>ValueTuple.Create(a, b)</c>.</summary>
    private static bool CreatesTuple(MethodInfo method)
        => method.Name == nameof(ValueTuple.Create)
           && (method.DeclaringType == typeof(ValueTuple) || method.DeclaringType == typeof(Tuple) || method.DeclaringType == typeof(KeyValuePair));

    /// <summary>
    /// Finds the outermost client code in the body of a delegate that reads the row. The delegate has the entity as it was
    /// loaded, so a navigation that no Include loads would be empty there: that is an error.
    /// </summary>
    private sealed class DelegateCodeFinder(List<Expression> found) : ExpressionVisitor
    {
        private bool _readsRow;

        public override Expression? Visit(Expression? node)
        {
            if (node is null)
            {
                return null;
            }

            if (node is MemberExpression { Expression: { } entity } member && LoadedWith(entity) is var (type, includes)
                && type.FindNavigation(member.Member.Name) is { } navigation && !includes.Children.Exists(c => ReferenceEquals(c.Navigation, navigation)))
            {
                throw TranslationErrors.Untranslatable(
                    node,
                    $"a delegate in the projection reads the navigation '{navigation.Name}', which is not loaded.",
                    "Load it with Include, or read it in the projection outside the delegate.");
            }

            var outer = _readsRow;
            var count = found.Count;
            _readsRow = node is BindingExpression;
            base.Visit(node);
            if (_readsRow && IsClientCode(node) && ColumnsOf(node) is null && !IsColumn(node))
            {
                found.RemoveRange(count, found.Count - count);
                found.Add(node);
            }

            _readsRow |= outer;
            return node;
        }

        protected override Expression VisitExtension(Expression node) => node;

        /// <summary>The type of an entity of the row, and the navigations loaded with it.</summary>
        private static (IEntityType Type, IncludeNode Includes)? LoadedWith(Expression node)
            => node switch
            {
                EntityBinding entity => (entity.EntityType, entity.Includes),
                MemberExpression { Expression: { } instance } member when LoadedWith(instance) is var (_, includes)
                    && includes.Children.Find(c => c.Navigation!.Name == member.Member.Name) is { Navigation.IsCollection: false } include
                    => (include.Navigation.TargetEntityType, include),
                _ => null,
            };

        /// <summary>A mapped property of the row's entity: a value that was read, although a member access is left to read it.</summary>
        private static bool IsColumn(Expression node)
            => node is MemberExpression { Expression: { } instance } member && ColumnsOf(instance)?.FindProperty(member.Member.Name) is not null;

        private static ITypeBase? ColumnsOf(Expression node)
            => node switch
            {
                EntityBinding entity => entity.EntityType,
                ComplexBinding complex => complex.ComplexType,
                MemberExpression { Expression: { } instance } member => ColumnsOf(instance)?.FindComplexProperty(member.Member.Name)?.ComplexType,
                _ => null,
            };
    }

    // ------------------------------------------------------------------ shaper building

    private Expression Build(Expression projection, Level level) => new ShaperBuilder(this, level, null).Visit(projection)!;

    /// <summary>
    /// Whether the client code of <paramref name="projection"/> may read a collection that the following rows fill (a
    /// collection projection or an entity with included collections passed to a method, constructor or member
    /// initializer). Anonymous types only store their values, so they need no deferral. An array projection
    /// (<c>ToArray()</c>) is filled as a list and becomes the array once complete, so whatever holds it is deferred.
    /// </summary>
    private static bool NeedsDeferral(Expression projection)
        => projection switch
        {
            CollectionBinding { Type.IsArray: true } => true,
            BindingExpression or QueryParameterExpression or ConstantExpression => false,
            NewExpression { Members: not null } @new => @new.Arguments.Any(NeedsDeferral),
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs, Method: null } convert
                => NeedsDeferral(convert.Operand),
            _ => QueryTranslator.HasCollections(projection),
        };

    /// <summary>
    /// Splits a shaper whose client code must wait for the following rows (QRY-8): the returned expression reads every
    /// value of the current row into an array (entities, scalars, started collections); <c>Finish</c> runs the client
    /// code over that array once all rows of the result were read and its collections are complete.
    /// </summary>
    private (Expression Capture, Func<ShaperContext, object?[], object?> Finish) BuildDeferred(Expression projection, Level level)
    {
        var capture = new Capture();
        var client = new ShaperBuilder(this, level, capture).Visit(projection)!;
        var finish = Expression.Lambda<Func<ShaperContext, object?[], object?>>(
                client.Type == typeof(object) ? client : Expression.Convert(client, typeof(object)),
                ContextParameter,
                capture.Values)
            .Compile(preferInterpretation: !RuntimeFeature.IsDynamicCodeCompiled);

        var values = Expression.Variable(typeof(object?[]), "values");
        return (capture.ReadInto(values, values), finish);
    }

    /// <summary>The row values a deferred shaper reads (<see cref="BuildDeferred"/>) and the parameter its client code reads them from.</summary>
    private sealed class Capture
    {
        public ParameterExpression Values { get; } = Expression.Parameter(typeof(object?[]), "values");

        /// <summary>The reads of the current row, each typed <see cref="object"/>.</summary>
        public List<Expression> Reads { get; } = [];

        /// <summary>Adds a read of the current row; returns the expression that reads its value back, typed <see cref="object"/>.</summary>
        public Expression Add(Expression read)
        {
            var slot = Expression.ArrayIndex(Values, Expression.Constant(Reads.Count));
            Reads.Add(read.Type == typeof(object) ? read : Expression.Convert(read, typeof(object)));
            return slot;
        }

        public Expression Add(Expression read, Type type) => Expression.Convert(Add(read), type);

        /// <summary>
        /// <c>values = new object[n]; values[0] = &lt;first value&gt;; ...; return result</c>. (NewArrayInit needs dynamic code.)
        /// </summary>
        public Expression ReadInto(ParameterExpression values, Expression result)
        {
            var statements = new List<Expression>(Reads.Count + 2)
            {
                Expression.Assign(values, Expression.Call(ShaperRuntime.NewValuesMethod, Expression.Constant(Reads.Count))),
            };
            for (var i = 0; i < Reads.Count; i++)
            {
                statements.Add(Expression.Assign(Expression.ArrayAccess(values, Expression.Constant(i)), Reads[i]));
            }

            statements.Add(result);
            return Expression.Block(result.Type, [values], statements);
        }
    }

    private sealed class ShaperBuilder(PlanCompiler compiler, Level level, Capture? capture) : ExpressionVisitor
    {
        private string? _nameHint;
        private bool _inLambda;

        /// <summary>
        /// Visits a node and notes it when it is client code (QRY-8): the innermost node, since that one has no
        /// translation, while the code around it may have one. A lambda belongs to the call it is passed to; without one (a
        /// constructor or initializer takes it), its code that reads the row is noted.
        /// </summary>
        public override Expression? Visit(Expression? node)
        {
            var noted = compiler._clientCode.Count;
            var delegates = compiler._delegateCode.Count;
            var result = VisitNode(node);
            if (node is not null && !_inLambda && IsClientCode(node))
            {
                compiler._delegateCode.RemoveRange(delegates, compiler._delegateCode.Count - delegates);
                if (compiler._clientCode.Count == noted)
                {
                    compiler._clientCode.Add(node);
                }
            }

            return result;
        }

        private Expression? VisitNode(Expression? node)
        {
            switch (node)
            {
                case ScalarBinding scalar:
                    return capture is null ? compiler.ReadScalar(scalar, level, _nameHint) : compiler.CaptureScalar(scalar, level, _nameHint, capture);
                case EntityBinding entity:
                    return Read(
                        Expression.Call(ShaperRuntime.EntityMethod, ContextParameter, ReaderParameter, Expression.Constant(compiler.BuildEntity(entity, entity.Includes, level))),
                        entity.Type);
                case ComplexBinding complex:
                {
                    var value = Expression.Call(ShaperRuntime.ComplexMethod, ReaderParameter, Expression.Constant(compiler.BuildComplex(complex, level)));
                    if (!complex.IsNullable || !complex.Type.IsValueType || Nullable.GetUnderlyingType(complex.Type) is not null)
                    {
                        return Read(value, complex.Type);
                    }

                    // Opt.Value of an optional struct without a value: a clear error instead of unboxing null.
                    var boxed = Expression.Variable(typeof(object), "complex");
                    var description = $"'{_nameHint ?? complex.ComplexProperty.Name}'";
                    return Expression.Block(
                        [boxed],
                        Expression.Assign(boxed, Read(value, typeof(object))),
                        Expression.Condition(
                            Expression.ReferenceEqual(boxed, Expression.Constant(null)),
                            Expression.Throw(Expression.Call(ShaperRuntime.NullResultMethod, Expression.Constant(description), Expression.Constant(complex.Type, typeof(Type))), complex.Type),
                            Expression.Convert(boxed, complex.Type)));
                }

                case CollectionBinding collection:
                {
                    var index = compiler.BuildCollection(collection, level);
                    var start = Expression.Call(ShaperRuntime.StartCollectionMethod, ContextParameter, ReaderParameter, Expression.Constant(index));
                    if (!collection.Type.IsArray)
                    {
                        return Read(start, collection.Type);
                    }

                    // ToArray(): the row captures the list being filled; the deferred client code reads it as an array.
                    if (capture is null)
                    {
                        throw new InvalidOperationException("EF Micro: internal error: an array projection was shaped without deferral.");
                    }

                    return Expression.Convert(
                        Expression.Call(ShaperRuntime.ToArrayMethod, capture.Add(start), Expression.Constant(compiler._nodes[index]!.Collection, typeof(CollectionFactory.Accessor))),
                        collection.Type);
                }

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

        protected override Expression VisitMember(MemberExpression node)
        {
            var instance = Visit(node.Expression);
            return OnStruct(instance, node.Expression, node.Update);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var (instance, arguments) = (Visit(node.Object), Visit(node.Arguments));
            return OnStruct(instance, node.Object, i => node.Update(i, arguments));
        }

        /// <summary>
        /// A member of a struct computed from row values, read from a variable: the compiler cannot take the address of an
        /// expression that may throw, as reading a value does (<c>new TimeSpan(0, o.Minutes, 0).TotalHours</c>).
        /// </summary>
        private static Expression OnStruct(Expression? instance, Expression? original, Func<Expression?, Expression> access)
        {
            if (instance is null || ReferenceEquals(instance, original) || !instance.Type.IsValueType)
            {
                return access(instance);
            }

            var value = Expression.Variable(instance.Type, "value");
            return Expression.Block([value], Expression.Assign(value, instance), access(value));
        }

        protected override MemberAssignment VisitMemberAssignment(MemberAssignment node)
        {
            _nameHint = node.Member.Name;
            var result = base.VisitMemberAssignment(node);
            _nameHint = null;
            return result;
        }

        protected override Expression VisitUnary(UnaryExpression node)
            => node.NodeType == ExpressionType.Quote && capture is null ? WithRowValues(node) : base.VisitUnary(node);

        /// <summary>
        /// A delegate may run when the reader is at another row or closed, so the values it uses are read with its row and it
        /// gets them in an array.
        /// </summary>
        private Expression WithRowValues(Expression lambda)
        {
            var row = new Capture();
            var client = new ShaperBuilder(compiler, level, row) { _nameHint = _nameHint }.Visit(lambda)!;
            return row.Reads.Count == 0 ? client : row.ReadInto(row.Values, client);
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            if (capture is null)
            {
                return WithRowValues(node);
            }

            var outer = _inLambda;
            if (!outer)
            {
                new DelegateCodeFinder(compiler._delegateCode).Visit(node.Body);
            }

            _inLambda = true;
            var result = base.VisitLambda(node);
            _inLambda = outer;
            return result;
        }

        protected override Expression VisitExtension(Expression node) => node;

        /// <summary>A value read from the current row, or from the captured values when the client code is deferred.</summary>
        private Expression Read(Expression read, Type type) => capture is null ? Expression.Convert(read, type) : capture.Add(read, type);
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

        // SQL made from parameters only tells no store type (start.AddDays(o.Days)): the value is read as its C# type.
        var mapping = sql.TypeMapping
                      ?? Sql.TypeMappingSource.FindMapping(scalar.Type)
                      ?? throw TranslationErrors.Untranslatable(scalar, $"there is no store type for values of type '{scalar.Type.Name}'.");
        var type = scalar.Type;
        var target = Nullable.GetUnderlyingType(type) ?? type;
        var description = Describe(sql, nameHint);
        if (allowNull)
        {
            return Expression.Call(
                ShaperRuntime.ReadMethod, ReaderParameter, Expression.Constant(ordinal), Expression.Constant(mapping, typeof(Storage.TypeMapping)), Expression.Constant(target, typeof(Type)), Expression.Constant(description));
        }

        var nonNullable = type.IsValueType && Nullable.GetUnderlyingType(type) is null;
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
            Expression.Call(
                ShaperRuntime.ReadMethod, ReaderParameter, Expression.Constant(ordinal), Expression.Constant(mapping, typeof(Storage.TypeMapping)), Expression.Constant(target, typeof(Type)), Expression.Constant(description)),
            type);
    }

    /// <summary>
    /// Captures a scalar for deferred client code (<see cref="BuildDeferred"/>): the row value is read as an object (null
    /// for NULL) and converted when the client code runs, so a NULL read into a non-nullable type fails only if the client
    /// code uses it, as it would have when shaping the row directly.
    /// </summary>
    private Expression CaptureScalar(ScalarBinding scalar, Level level, string? nameHint, Capture capture)
    {
        var slot = capture.Add(ReadScalar(scalar, level, nameHint, allowNull: true));
        var type = scalar.Type;
        if (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null)
        {
            return Expression.Convert(slot, type);
        }

        var description = Describe(Sql.ApplyDefaultTypeMapping(scalar.Sql), nameHint);
        return Expression.Condition(
            Expression.ReferenceEqual(slot, Expression.Constant(null)),
            Expression.Throw(Expression.Call(ShaperRuntime.NullResultMethod, Expression.Constant(description), Expression.Constant(type, typeof(Type))), type),
            Expression.Convert(slot, type));
    }

    /// <summary>
    /// What a scalar of the result is, for errors reading it: the column (and the member it is projected into, when that
    /// has another name), the projected member, or a computed value.
    /// </summary>
    private static string Describe(SqlExpression sql, string? nameHint)
        => sql is ColumnExpression column
            ? nameHint is null || nameHint == column.Name ? $"the column '{column.Name}'" : $"the column '{column.Name}' (projected as '{nameHint}')"
            : nameHint is null ? "a computed value" : $"'{nameHint}'";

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
        var info = new EntityShaperInfo(entityType, new EntityMaterializer(entityType, properties, ordinals, isOptional: entity.IsNullable && entityType.IsKeyless), keyOrdinals, entity.IsNullable);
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
        var (childLevel, projection, _) = JoinCollection(level, inner, needsMarker: false, include);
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
                "End the collection with ToList(), ToHashSet() or ToArray().");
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
        if (NeedsDeferral(projection))
        {
            var (capture, finish) = BuildDeferred(projection, childLevel);
            node.Element = CompileShaper(capture);
            node.Finish = finish;
        }
        else
        {
            node.Element = CompileShaper(Build(projection, childLevel));
        }

        return index;
    }

    private static bool IsSupportedCollectionType(Type type)
    {
        if (type.IsSZArray)
        {
            return true;
        }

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
    /// For an included collection, <paramref name="include"/> is its Include node: references it includes that the
    /// collection's query already joined (a required principal with a query filter, Q-8) are read from that join, not
    /// joined again.
    /// </summary>
    private (Level Level, Expression Projection, SqlExpression? Marker) JoinCollection(Level parent, ShapedQuery inner, bool needsMarker, IncludeNode? include = null)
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
            var pushed = _translator.Pushdown(inner, includedReferences: include);
            var derived = (SelectExpression)pushed.Select.Tables[0];
            if (needsMarker)
            {
                var constant = Sql.ApplyDefaultTypeMapping(Sql.Constant(1));
                var names = derived.Projections.Select(p => p.Alias).ToHashSet(StringComparer.OrdinalIgnoreCase);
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
            var element = projection;
            projection = QueryTranslator.MakeNullable(projection, hasMarker: marker is not null);
            if (include is not null && element is EntityBinding source && projection is EntityBinding nullable)
            {
                // The element may be absent (outer join): so may its joined references.
                QueryTranslator.CarryIncludedReferences(source, nullable, include, joined => (EntityBinding)QueryTranslator.MakeNullable(joined));
            }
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
