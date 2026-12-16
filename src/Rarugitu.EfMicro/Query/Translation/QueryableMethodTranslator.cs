using System.Linq.Expressions;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Sql;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Translates the chain of <see cref="Queryable"/> operators into a <see cref="ShapedQuery"/> (ARCHITECTURE.md §6 step 4).
/// Each operator has its own <c>Translate*</c> method; lambda bodies are translated by <see cref="SqlTranslator"/>.
/// </summary>
internal sealed class QueryableMethodTranslator
{
    /// <summary>The QRY-2 operators that are in V1 scope; the ones not handled yet throw <see cref="NotImplementedException"/>.</summary>
    private static readonly HashSet<string> V1Operators = new(StringComparer.Ordinal)
    {
        "Where", "Select", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Skip", "Take",
        "First", "FirstOrDefault", "Single", "SingleOrDefault", "Last", "LastOrDefault", "Any", "All", "Count", "LongCount",
        "Sum", "Min", "Max", "Average", "Distinct", "Contains", "Join", "GroupJoin", "SelectMany", "DefaultIfEmpty",
        "LeftJoin", "RightJoin", "GroupBy", "Union", "Concat", "Intersect", "Except", "ElementAt", "ElementAtOrDefault",
    };

    private readonly QueryCompilationContext _context;
    private readonly SqlTranslator _sql;

    public QueryableMethodTranslator(QueryCompilationContext context)
    {
        _context = context;
        _sql = new SqlTranslator(context);
    }

    private SqlExpressionFactory Sql => _context.SqlFactory;

    /// <summary>Translates <paramref name="query"/> and applies the final projection.</summary>
    public ShapedQuery Translate(Expression query)
    {
        var shaped = Visit(query);
        ApplyFinalProjection(shaped);
        if (_context.Tags.Count > 0)
        {
            shaped.Select = shaped.Select.WithTags(_context.Tags.ToArray());
        }

        return shaped;
    }

    private ShapedQuery Visit(Expression expression)
        => expression switch
        {
            EntityQueryRootExpression root => CreateRoot(root),
            MethodCallExpression call when call.Method.DeclaringType == typeof(Queryable) => TranslateQueryableMethod(call),
            MethodCallExpression { Method.Name: nameof(MicroQueryableExtensions.Include) or nameof(MicroQueryableExtensions.ThenInclude) } call
                when call.Method.DeclaringType == typeof(MicroQueryableExtensions)
                => throw TranslationErrors.NotImplemented("Include/ThenInclude", "REL-3"),
            _ => throw TranslationErrors.Untranslatable(expression, "it is not a query operator EF Micro knows."),
        };

    private ShapedQuery CreateRoot(EntityQueryRootExpression root)
    {
        var entityType = _context.Model.GetEntityType(root.EntityType);
        if (_context.ActiveFilters(entityType).Any())
        {
            throw TranslationErrors.NotImplemented(
                $"global query filters (querying '{entityType.DisplayName}', which has filters; use IgnoreQueryFilters() until they are)",
                "FLT-1");
        }

        var alias = _context.CreateTableAlias(entityType.ClrType.Name);
        var table = new TableExpression(entityType.TableName, entityType.Schema, alias);
        var select = new SelectExpression([], [table]);
        return new ShapedQuery(select, new EntityProjection(entityType, alias), entityType.ClrType);
    }

    private ShapedQuery TranslateQueryableMethod(MethodCallExpression call)
    {
        var name = call.Method.Name;
        var source = Visit(call.Arguments[0]);
        if (source.Cardinality != ResultCardinality.Enumerable)
        {
            throw TranslationErrors.Untranslatable(call, $"'{name}' cannot follow a single-result operator.");
        }

        switch (name)
        {
            case nameof(Queryable.Where) when IsLambda(call, 1, 1):
                return TranslateWhere(source, GetLambda(call, 1));

            case nameof(Queryable.Select) when IsLambda(call, 1, 1) && IsIdentity(GetLambda(call, 1)):
                return source;

            case nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) when call.Arguments.Count == 2:
                return TranslateOrderBy(source, GetLambda(call, 1), ascending: name == nameof(Queryable.OrderBy), thenBy: false);

            case nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending) when call.Arguments.Count == 2:
                return TranslateOrderBy(source, GetLambda(call, 1), ascending: name == nameof(Queryable.ThenBy), thenBy: true);

            case nameof(Queryable.Skip):
                return TranslateSkip(source, call);

            case nameof(Queryable.Take) when call.Arguments[1].Type == typeof(int):
                return TranslateTake(source, call);

            case nameof(Queryable.First) or nameof(Queryable.FirstOrDefault) or nameof(Queryable.Single) or nameof(Queryable.SingleOrDefault)
                when call.Arguments.Count == 1 || IsLambda(call, 1, 1):
                return TranslateSingleResult(source, call);

            case nameof(Queryable.Count) or nameof(Queryable.LongCount) when call.Arguments.Count == 1 || IsLambda(call, 1, 1):
                return TranslateCount(source, call);
        }

        if (V1Operators.Contains(name))
        {
            throw TranslationErrors.NotImplemented($"the LINQ operator '{name}' in this form", "QRY-2");
        }

        throw TranslationErrors.Untranslatable(call, $"the LINQ operator '{name}' is not supported by EF Micro.");
    }

    // ------------------------------------------------------------------ operators

    private ShapedQuery TranslateWhere(ShapedQuery source, LambdaExpression predicate)
    {
        RequireNoPaging(source, "Where");
        var entity = RequireEntity(source, predicate);
        var sql = _sql.TranslatePredicate(predicate, entity);
        source.Select = source.Select.WithPredicate(Sql.AndAlsoOptional(source.Select.Predicate, sql));
        return source;
    }

    private ShapedQuery TranslateOrderBy(ShapedQuery source, LambdaExpression keySelector, bool ascending, bool thenBy)
    {
        RequireNoPaging(source, thenBy ? "ThenBy" : "OrderBy");
        var entity = RequireEntity(source, keySelector);
        var key = _sql.TranslateLambda(keySelector, entity);
        var ordering = new OrderingExpression(key, ascending);
        source.Select = source.Select.WithOrderings(thenBy ? [.. source.Select.Orderings, ordering] : [ordering]);
        return source;
    }

    private ShapedQuery TranslateSkip(ShapedQuery source, MethodCallExpression call)
    {
        if (source.Select.Limit is not null || source.Select.Offset is not null)
        {
            throw TranslationErrors.NotImplemented("Skip after Skip/Take (requires a subquery)", "QRY-2");
        }

        source.Select = source.Select.WithOffset(_sql.TranslateStandalone(call.Arguments[1]));
        return source;
    }

    private ShapedQuery TranslateTake(ShapedQuery source, MethodCallExpression call)
    {
        if (source.Select.Limit is not null)
        {
            throw TranslationErrors.NotImplemented("Take after Take (requires a subquery)", "QRY-2");
        }

        source.Select = source.Select.WithLimit(_sql.TranslateStandalone(call.Arguments[1]));
        return source;
    }

    private ShapedQuery TranslateSingleResult(ShapedQuery source, MethodCallExpression call)
    {
        if (call.Arguments.Count == 2)
        {
            source = TranslateWhere(source, GetLambda(call, 1));
        }

        var single = call.Method.Name is nameof(Queryable.Single) or nameof(Queryable.SingleOrDefault);
        if (source.Select.Limit is not null)
        {
            throw TranslationErrors.NotImplemented($"{call.Method.Name} after Take (requires a subquery)", "QRY-2");
        }

        source.Select = source.Select.WithLimit(Sql.Constant(single ? 2 : 1, typeof(int)));
        source.Cardinality = call.Method.Name switch
        {
            nameof(Queryable.First) => ResultCardinality.First,
            nameof(Queryable.FirstOrDefault) => ResultCardinality.FirstOrDefault,
            nameof(Queryable.Single) => ResultCardinality.Single,
            _ => ResultCardinality.SingleOrDefault,
        };
        return source;
    }

    private ShapedQuery TranslateCount(ShapedQuery source, MethodCallExpression call)
    {
        if (call.Arguments.Count == 2)
        {
            source = TranslateWhere(source, GetLambda(call, 1));
        }

        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct)
        {
            throw TranslationErrors.NotImplemented($"{call.Method.Name} after Skip/Take/Distinct (requires a subquery)", "QRY-2");
        }

        var isLong = call.Method.Name == nameof(Queryable.LongCount);
        var count = Sql.Function("COUNT", [Sql.Fragment("*")], isLong ? typeof(long) : typeof(int), isNullable: false);
        source.Select = source.Select.WithOrderings([]);
        source.Projection = new ScalarProjection(count);
        source.ElementType = count.Type;
        source.Cardinality = ResultCardinality.Scalar;
        return source;
    }

    // ------------------------------------------------------------------ projection

    private void ApplyFinalProjection(ShapedQuery shaped)
    {
        switch (shaped.Projection)
        {
            case EntityProjection entity:
            {
                var projections = new List<ProjectionExpression>(entity.EntityType.ColumnProperties.Count);
                foreach (var property in entity.EntityType.ColumnProperties)
                {
                    var nullable = property.IsNullable || property.ComplexPath.Any(c => c.IsNullable);
                    var column = new ColumnExpression(property.ColumnName, entity.TableAlias, property.ClrType, property.TypeMapping, nullable);
                    projections.Add(new ProjectionExpression(column, property.ColumnName));
                }

                shaped.Select = shaped.Select.WithProjections(projections);
                break;
            }

            case ScalarProjection scalar:
                shaped.Select = shaped.Select.WithProjections([new ProjectionExpression(Sql.ApplyDefaultTypeMapping(scalar.Expression), string.Empty)]);
                break;
        }
    }

    // ------------------------------------------------------------------ helpers

    private static void RequireNoPaging(ShapedQuery source, string operatorName)
    {
        if (source.Select.Limit is not null || source.Select.Offset is not null || source.Select.IsDistinct)
        {
            throw TranslationErrors.NotImplemented($"{operatorName} after Skip/Take/Distinct (requires a subquery)", "QRY-2");
        }
    }

    private static EntityProjection RequireEntity(ShapedQuery source, Expression lambda)
        => source.Projection as EntityProjection
           ?? throw TranslationErrors.NotImplemented($"operators after a projection ('{TranslationErrors.Print(lambda)}')", "QRY-2");

    private static bool IsLambda(MethodCallExpression call, int index, int parameterCount)
        => call.Arguments.Count > index && Unquote(call.Arguments[index]) is LambdaExpression lambda && lambda.Parameters.Count == parameterCount;

    private static LambdaExpression GetLambda(MethodCallExpression call, int index) => (LambdaExpression)Unquote(call.Arguments[index]);

    private static Expression Unquote(Expression expression)
        => expression is UnaryExpression { NodeType: ExpressionType.Quote } quote ? quote.Operand : expression;

    private static bool IsIdentity(LambdaExpression lambda) => lambda.Body == lambda.Parameters[0];
}
