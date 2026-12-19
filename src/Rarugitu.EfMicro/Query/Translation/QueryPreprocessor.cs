using System.Linq.Expressions;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Step 3 of the pipeline (ARCHITECTURE.md §6): normalizes the query before translation. Query-level markers
/// (<c>IgnoreQueryFilters</c>, <c>TagWith</c>, <c>AsSplitQuery</c>/<c>AsSingleQuery</c>, <c>AllowClientEvaluation</c>) are
/// recorded on the <see cref="QueryCompilationContext"/> and removed from the tree.
/// </summary>
/// <remarks>Filter application, navigation expansion and Include collection belong here too (FLT-2, REL-2, REL-3).</remarks>
internal sealed class QueryPreprocessor(QueryCompilationContext context) : ExpressionVisitor
{
    public Expression Process(Expression query) => Visit(query);

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (node.Method.DeclaringType != typeof(MicroQueryableExtensions))
        {
            return base.VisitMethodCall(node);
        }

        switch (node.Method.Name)
        {
            case nameof(MicroQueryableExtensions.IgnoreQueryFilters):
                if (node.Arguments.Count == 1)
                {
                    context.IgnoreAllQueryFilters = true;
                }
                else
                {
                    foreach (var name in (IEnumerable<string>)GetConstant(node.Arguments[1])!)
                    {
                        context.IgnoredQueryFilters.Add(name);
                    }
                }

                return Visit(node.Arguments[0]);

            case nameof(MicroQueryableExtensions.TagWith):
                if (node.Arguments[1] is QueryParameterExpression tag)
                {
                    // A-2: the tag's text is a value of the execution (ParameterExtractor), not part of the plan.
                    context.TagParameters.Insert(0, tag.Name);
                }
                else
                {
                    context.Tags.Insert(0, (string)GetConstant(node.Arguments[1])!);
                }

                return Visit(node.Arguments[0]);

            case nameof(MicroQueryableExtensions.AsSplitQuery):
                context.SplitQuery ??= true;
                return Visit(node.Arguments[0]);

            case nameof(MicroQueryableExtensions.AsSingleQuery):
                context.SplitQuery ??= false;
                return Visit(node.Arguments[0]);

            case nameof(MicroQueryableExtensions.AllowClientEvaluation):
                context.AllowClientEvaluation = true;
                return Visit(node.Arguments[0]);

            default:
                return base.VisitMethodCall(node);
        }
    }

    private static object? GetConstant(Expression expression)
        => expression is ConstantExpression constant
            ? constant.Value
            : throw TranslationErrors.Untranslatable(expression, "this argument must be a constant.");
}
