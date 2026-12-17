using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Projection translation (QRY-2, QRY-3): the C# shape of each result element over bindings. Translatable parts become
/// SQL values; collections become <see cref="CollectionBinding"/>s; everything else stays as C# and runs on the client
/// in the final projection only (QRY-8).
/// </summary>
internal sealed partial class QueryTranslator
{
    internal Expression TranslateProjection(Expression expression)
    {
        switch (expression)
        {
            case ScalarBinding or EntityBinding or ComplexBinding or CollectionBinding or GroupingBinding:
                return expression;

            case CollectionNavigationBinding navigation:
            {
                var query = CreateNavigationQuery(navigation.Parent, navigation.Navigation);
                return new CollectionBinding(query, navigation.Type, query.ElementType, null);
            }

            case GroupJoinBinding group:
            {
                var query = CreateGroupJoinQuery(group);
                return new CollectionBinding(query, group.Type, query.ElementType, null);
            }

            case ConstantExpression or QueryParameterExpression or ParameterExpression or LambdaExpression:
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
                    resolved = Resolve(member);
                }
                catch (InvalidOperationException e) when (e is not QueryInternalException)
                {
                    // An unmapped member (a computed C# property): read it from the materialized object on the client.
                    return new ChildProjector(this).Project(member);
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

        if (TryTranslateSql(expression, out var sql))
        {
            return new ScalarBinding(AsValue(sql!), expression.Type);
        }

        // Client evaluation, allowed only in the projection: translate the parts and keep the C# node.
        return new ChildProjector(this).Project(expression);
    }

    /// <summary>A sequence inside a projection: <c>o.Lines.Select(…).ToList()</c>, <c>c.Orders</c>, <c>group</c>.</summary>
    private bool IsCollectionProjection(MethodCallExpression call)
    {
        if (!IsSequenceOperator(call.Method) || !IsSequenceType(call.Type))
        {
            return false;
        }

        if (call.Method.Name is nameof(Enumerable.ToList) or nameof(Enumerable.ToHashSet) or nameof(Enumerable.ToArray) or nameof(Enumerable.AsEnumerable))
        {
            return true;
        }

        var root = call.Arguments[0];
        while (root is MethodCallExpression inner && IsSequenceOperator(inner.Method))
        {
            root = inner.Arguments[0];
        }

        return Resolve(root) is CollectionNavigationBinding or GroupJoinBinding || IsQueryExpression(root) || root is EntityQueryRootExpression;
    }

    private CollectionBinding TranslateCollectionProjection(MethodCallExpression call)
    {
        if (call.Method.Name == nameof(Enumerable.ToArray))
        {
            throw TranslationErrors.Untranslatable(
                call,
                "arrays are not supported as collection projections.",
                "Use ToList() (or ToHashSet()) for collections inside Select.");
        }

        if (IsGroupingChain(call.Method.Name is nameof(Enumerable.ToList) or nameof(Enumerable.ToHashSet) or nameof(Enumerable.AsEnumerable) ? call.Arguments[0] : call))
        {
            throw TranslationErrors.Untranslatable(
                call,
                "the elements of a group cannot be projected as a collection.",
                "Project aggregates of the group, or load the rows and group them on the client.");
        }

        var source = call.Method.Name is nameof(Enumerable.ToList) or nameof(Enumerable.ToHashSet) or nameof(Enumerable.AsEnumerable)
            ? call.Arguments[0]
            : call;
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
