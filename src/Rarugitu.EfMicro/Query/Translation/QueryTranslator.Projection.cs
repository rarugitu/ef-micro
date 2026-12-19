using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Projection translation (QRY-2, QRY-3): the C# shape of each result element over bindings. Translatable parts become
/// SQL values; collections become <see cref="CollectionBinding"/>s; everything else stays as C#. In the final projection
/// that C# shapes the result or, where the query or its context allows it, computes values on the client (QRY-8, see
/// <see cref="PlanCompiler"/>); anywhere else it is a translation error.
/// </summary>
internal sealed partial class QueryTranslator
{
    // Why C# that stayed in a projection has no translation, by what it calls or does (UntranslatableReason).
    private readonly Dictionary<object, string> _untranslatable = [];

    internal Expression TranslateProjection(Expression expression)
    {
        switch (expression)
        {
            case ScalarBinding or EntityBinding or ComplexBinding or CollectionBinding or GroupingBinding:
                return expression;

            case CollectionNavigationBinding navigation:
            {
                var query = CreateNavigationQuery(navigation);
                return new CollectionBinding(query, navigation.Type, query.ElementType, null);
            }

            case GroupJoinBinding group:
            {
                var query = CreateGroupJoinQuery(group);
                return new CollectionBinding(query, group.Type, query.ElementType, null);
            }

            case ConstantExpression or QueryParameterExpression or ParameterExpression or LambdaExpression:
                return expression;

            // A literal passed as an object (string.Format("{0}", 5)) has no store type, and needs none.
            case UnaryExpression { NodeType: ExpressionType.Convert, Operand: ConstantExpression } boxed when boxed.Type == typeof(object):
                return expression;

            case NewExpression @new:
            {
                var arguments = new Expression[@new.Arguments.Count];
                for (var i = 0; i < arguments.Length; i++)
                {
                    arguments[i] = TranslateProjection(@new.Arguments[i]);
                }

                return @new.Update(arguments);
            }

            case MemberInitExpression init:
            {
                var @new = (NewExpression)TranslateProjection(init.NewExpression);
                var bindings = new MemberBinding[init.Bindings.Count];
                for (var i = 0; i < bindings.Length; i++)
                {
                    bindings[i] = init.Bindings[i] is MemberAssignment assignment
                        ? assignment.Update(TranslateProjection(assignment.Expression))
                        : init.Bindings[i];
                }

                return init.Update(@new, bindings);
            }

            case MemberExpression member:
            {
                Expression resolved;
                try
                {
                    using var attempt = TranslationErrors.Attempt();
                    resolved = Resolve(member);
                }
                catch (InvalidOperationException e) when (e is not QueryInternalException)
                {
                    // An unmapped member (a computed C# property): read it from the materialized object on the client.
                    return ProjectOnClient(member, e.Message);
                }

                if (!ReferenceEquals(resolved, member))
                {
                    return TranslateProjection(resolved);
                }

                break;
            }

            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs } convert
                when Resolve(convert.Operand) is EntityBinding or ComplexBinding:
                return convert.Update(TranslateProjection(convert.Operand));

            case MethodCallExpression call when IsCollectionProjection(call):
                return TranslateCollectionProjection(call);

            case MethodCallExpression call when IsSequenceOperator(call.Method) && IsSingleResultOperator(call.Method.Name) && !IsScalarType(call.Type):
                return TranslateProjection(Resolve(call));
        }

        // An aggregate over a group runs only in SQL (groups are never loaded, so there is no client fallback): when it
        // cannot be translated, report why.
        if (expression is MethodCallExpression { Arguments.Count: > 0 } aggregate && IsSequenceOperator(aggregate.Method) && IsGroupingChain(aggregate.Arguments[0]))
        {
            return new ScalarBinding(AsValue(TranslateSql(expression)), expression.Type);
        }

        if (TryTranslateSql(expression, out var sql, out var reason))
        {
            if (sql!.TypeMapping is not null || Sql.TypeMappingSource.FindMapping(expression.Type) is not null)
            {
                return new ScalarBinding(AsValue(sql), expression.Type);
            }

            // An object is not a SQL value (c.Flag ? null : new Dto()), only its parts can be.
            reason = $"there is no store type for values of type '{expression.Type.Name}'.";
        }

        return ProjectOnClient(expression, reason!);
    }

    /// <summary>Keeps a C# node that has no translation and translates its parts.</summary>
    private Expression ProjectOnClient(Expression expression, string reason)
    {
        var projected = new ChildProjector(this).Project(expression);
        if (projected is MethodCallExpression call && !IsSequenceOperator(call.Method)
            && (call.Object is EntityBinding or ComplexBinding or CollectionBinding || call.Arguments.Any(a => a is EntityBinding or ComplexBinding or CollectionBinding)))
        {
            // SQL has no value for an entity or a collection, but the client has: what is missing is the method.
            reason = NoTranslation(call.Method);
        }

        _untranslatable.TryAdd(ReasonKey(expression), reason);
        return projected;
    }

    /// <summary>Why <paramref name="clientCode"/>, a C# node of a translated projection, has no translation.</summary>
    internal string UntranslatableReason(Expression clientCode) => FindUntranslatableReason(clientCode) ?? "it has no SQL translation.";

    private string? FindUntranslatableReason(Expression projection) => _untranslatable.GetValueOrDefault(ReasonKey(projection));

    /// <summary>What identifies a C# node after the projection around it was rewritten (its parts may have changed).</summary>
    private static object ReasonKey(Expression expression)
        => expression switch
        {
            MethodCallExpression call => call.Method,
            MemberExpression member => member.Member,
            _ => (expression.NodeType, expression.Type),
        };

    /// <summary>A sequence inside a projection: <c>o.Lines.Select(…).ToList()</c>, <c>c.Orders</c>, <c>group</c>.</summary>
    private bool IsCollectionProjection(MethodCallExpression call)
    {
        if (!IsSequenceOperator(call.Method) || !IsSequenceType(call.Type))
        {
            return false;
        }

        return call.Method.Name is nameof(Enumerable.ToList) or nameof(Enumerable.ToHashSet) or nameof(Enumerable.ToArray) or nameof(Enumerable.AsEnumerable)
               || IsCollectionChain(call.Arguments[0]);
    }

    /// <summary>
    /// Whether <paramref name="expression"/> is LINQ over a sequence SQL can read: a query root, a collection navigation, a
    /// GroupJoin group or a collection projected before.
    /// </summary>
    private bool IsCollectionChain(Expression expression)
    {
        while (expression is MethodCallExpression inner && IsSequenceOperator(inner.Method))
        {
            expression = inner.Arguments[0];
        }

        return IsQueryExpression(expression) || Resolve(expression) is CollectionNavigationBinding or GroupJoinBinding or CollectionBinding { Terminal: null };
    }

    /// <summary>
    /// Whether <paramref name="call"/> only copies a sequence into another collection type: <c>x.ToList()</c>,
    /// <c>ToArray()</c> (<see cref="List{T}"/> has its own), <c>ToHashSet()</c>, <c>AsEnumerable()</c>.
    /// </summary>
    internal static bool CopiesCollection(MethodCallExpression call)
        => call.Method.Name is nameof(Enumerable.ToList) or nameof(Enumerable.ToArray) or nameof(Enumerable.ToHashSet) or nameof(Enumerable.AsEnumerable)
           && (call.Object is null
               ? IsSequenceOperator(call.Method) && call.Arguments.Count == 1
               : call.Arguments.Count == 0 && call.Object.Type is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(List<>));

    private CollectionBinding TranslateCollectionProjection(MethodCallExpression call)
    {
        // ToArray: the elements are read into a list, which becomes the array once the result's collections are
        // complete (the plan compiler defers the code that reads it, QRY-8).
        var terminal = call.Method.Name is nameof(Enumerable.ToList) or nameof(Enumerable.ToHashSet) or nameof(Enumerable.ToArray) or nameof(Enumerable.AsEnumerable);
        if (IsGroupingChain(terminal ? call.Arguments[0] : call))
        {
            throw TranslationErrors.Untranslatable(
                call,
                "the elements of a group cannot be projected as a collection.",
                "Project aggregates of the group, or load the rows and group them on the client.");
        }

        var source = terminal ? call.Arguments[0] : call;
        var query = TranslateSequence(source);
        if (query.Cardinality != ResultCardinality.Enumerable)
        {
            throw TranslationErrors.Untranslatable(call, "this collection projection does not produce a sequence.");
        }

        return new CollectionBinding(query, call.Type, query.ElementType, call.Method.Name == nameof(Enumerable.ToHashSet) ? call.Method : null);
    }

    /// <summary>Keeps a client-evaluated node and translates each of its children.</summary>
    private sealed class ChildProjector(QueryTranslator translator) : ExpressionVisitor
    {
        private bool _root = true;

        public Expression Project(Expression expression) => Visit(expression)!;

        public override Expression? Visit(Expression? node)
        {
            if (node is null)
            {
                return null;
            }

            if (_root)
            {
                _root = false;
                return base.Visit(node);
            }

            return translator.TranslateProjection(node);
        }

        protected override Expression VisitLambda<T>(Expression<T> node) => node;

        protected override Expression VisitExtension(Expression node) => node;
    }
}
