using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Rarugitu.EfMicro.Generator.Analyzers
{
    /// <summary>
    /// Call-site checks on LINQ queries (DIA-3): several collection Includes without a split/single choice (EFM1004, REL-5)
    /// and <c>MicroFunctions</c> called outside an expression tree (EFM1005).
    /// </summary>
    /// <remarks>
    /// EFM1004 looks only at a query that is built and run in one expression: a query stored in a variable, returned or
    /// passed on as an <c>IQueryable</c> can still get <c>AsSplitQuery()</c>/<c>AsSingleQuery()</c> elsewhere, so it is not
    /// reported (G-6).
    /// </remarks>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class QueryAnalyzer : DiagnosticAnalyzer
    {
        /// <inheritdoc />
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
            ImmutableArray.Create(Diagnostics.MultipleCollectionIncludes, Diagnostics.DatabaseFunctionOutsideQuery);

        /// <inheritdoc />
        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(start =>
            {
                var extensions = start.Compilation.GetTypeByMetadataName("Rarugitu.EfMicro.MicroQueryableExtensions");
                var functions = start.Compilation.GetTypeByMetadataName("Rarugitu.EfMicro.MicroFunctions");
                var queryable = start.Compilation.GetTypeByMetadataName("System.Linq.Queryable");
                var expression = start.Compilation.GetTypeByMetadataName("System.Linq.Expressions.Expression`1");
                if (extensions is null)
                {
                    return;
                }

                start.RegisterOperationAction(
                    operationContext =>
                    {
                        var invocation = (IInvocationOperation)operationContext.Operation;
                        var containing = invocation.TargetMethod.ContainingType;
                        if (SymbolEqualityComparer.Default.Equals(containing, functions))
                        {
                            AnalyzeFunction(operationContext, invocation, expression);
                        }
                        else if (IsQueryOperator(invocation, extensions, queryable) && IsChainTop(invocation, extensions, queryable) && RunsHere(invocation))
                        {
                            AnalyzeIncludes(operationContext, invocation, extensions, queryable);
                        }
                    },
                    OperationKind.Invocation);
            });
        }

        internal static bool IsQueryOperator(IInvocationOperation invocation, INamedTypeSymbol extensions, INamedTypeSymbol? queryable)
            => invocation.TargetMethod.IsExtensionMethod
               && (SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, extensions)
                   || SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, queryable));

        /// <summary>Whether no other query operator consumes this call's result as its source.</summary>
        private static bool IsChainTop(IInvocationOperation invocation, INamedTypeSymbol extensions, INamedTypeSymbol? queryable)
        {
            IOperation current = invocation;
            while (current.Parent is IConversionOperation conversion)
            {
                current = conversion;
            }

            return !(current.Parent is IArgumentOperation { Parameter.Ordinal: 0 } argument
                     && argument.Parent is IInvocationOperation outer
                     && IsQueryOperator(outer, extensions, queryable));
        }

        /// <summary>
        /// Whether the query ends in this expression: an operator that runs it (ToListAsync, Count, ...), a foreach, or an
        /// argument that takes it as a plain sequence. A query left as an <c>IQueryable</c> can be changed further (G-6).
        /// </summary>
        private static bool RunsHere(IInvocationOperation top)
        {
            if (!IsQueryable(top.Type))
            {
                return true;
            }

            IOperation current = top;
            while (current.Parent is IConversionOperation conversion)
            {
                current = conversion;
            }

            return current.Parent switch
            {
                IForEachLoopOperation => true,
                IArgumentOperation { Parameter: { } parameter } => !IsQueryable(parameter.Type),
                _ => false,
            };
        }

        internal static bool IsQueryable(ITypeSymbol? type)
            => type is not null
               && (IsQueryableInterface(type) || type.AllInterfaces.Any(IsQueryableInterface));

        private static bool IsQueryableInterface(ITypeSymbol type)
            => type is INamedTypeSymbol { Name: "IQueryable", ContainingNamespace: { Name: "Linq", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } };

        private static void AnalyzeIncludes(OperationAnalysisContext context, IInvocationOperation top, INamedTypeSymbol extensions, INamedTypeSymbol? queryable)
        {
            var calls = new List<IInvocationOperation>();
            for (var current = top; current is not null && IsQueryOperator(current, extensions, queryable);)
            {
                calls.Add(current);
                var source = current.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value;
                while (source is IConversionOperation conversion)
                {
                    source = conversion.Operand;
                }

                current = source as IInvocationOperation;
            }

            calls.Reverse(); // source order
            var collectionPaths = new HashSet<string>();
            var path = string.Empty;
            Location? location = null;
            foreach (var call in calls)
            {
                var method = call.TargetMethod;
                if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, extensions))
                {
                    continue;
                }

                switch (method.Name)
                {
                    case "AsSplitQuery" or "AsSingleQuery":
                        return;

                    case "Include" or "ThenInclude" when method.TypeArguments.Length >= 2 && call.Arguments.Length >= 2:
                        var navigation = NavigationText(call.Arguments[1].Value);
                        path = method.Name == "Include" ? navigation : path + "." + navigation;
                        if (IsCollection(method.TypeArguments[method.TypeArguments.Length - 1]) && collectionPaths.Add(path))
                        {
                            location = call.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } ? access.Name.GetLocation() : call.Syntax.GetLocation();
                        }

                        break;
                }
            }

            if (collectionPaths.Count >= 2 && location is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.MultipleCollectionIncludes, location, collectionPaths.Count));
            }
        }

        /// <summary>
        /// The navigation path of an Include lambda without its parameter, so <c>c =&gt; c.Orders</c> and
        /// <c>x =&gt; x.Orders.Where(...)</c> are the same path (G-6).
        /// </summary>
        private static string NavigationText(IOperation argument)
        {
            var syntax = argument.Syntax;
            if (syntax is not LambdaExpressionSyntax { Body: ExpressionSyntax body } lambda)
            {
                return syntax.ToString();
            }

            var parameter = lambda switch
            {
                SimpleLambdaExpressionSyntax simple => simple.Parameter.Identifier.ValueText,
                ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } parenthesized => parenthesized.ParameterList.Parameters[0].Identifier.ValueText,
                _ => null,
            };

            // A filtered Include: drop the operators applied to the collection.
            while (Unwrap(body) is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax filter })
            {
                body = filter.Expression;
            }

            var names = new List<string>();
            var current = Unwrap(body);
            while (current is MemberAccessExpressionSyntax access)
            {
                names.Add(access.Name.Identifier.ValueText);
                current = Unwrap(access.Expression);
            }

            if (names.Count == 0 || current is not IdentifierNameSyntax identifier || identifier.Identifier.ValueText != parameter)
            {
                return lambda.Body.ToString();
            }

            names.Reverse();
            return string.Join(".", names);
        }

        private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
        {
            while (true)
            {
                switch (expression)
                {
                    case ParenthesizedExpressionSyntax parenthesized:
                        expression = parenthesized.Expression;
                        break;
                    case CastExpressionSyntax cast:
                        expression = cast.Expression;
                        break;
                    case PostfixUnaryExpressionSyntax { RawKind: (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.SuppressNullableWarningExpression } bang:
                        expression = bang.Operand;
                        break;
                    default:
                        return expression;
                }
            }
        }

        private static bool IsCollection(ITypeSymbol type)
            => type.SpecialType != SpecialType.System_String
               && (type is IArrayTypeSymbol
                   || type.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                   || type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);

        private static void AnalyzeFunction(OperationAnalysisContext context, IInvocationOperation invocation, INamedTypeSymbol? expression)
        {
            for (var parent = invocation.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is IAnonymousFunctionOperation lambda && IsExpressionTree(lambda.Parent?.Type, expression))
                {
                    return;
                }
            }

            var model = invocation.SemanticModel;
            foreach (var ancestor in invocation.Syntax.Ancestors())
            {
                if (ancestor is AnonymousFunctionExpressionSyntax function
                    && model?.GetTypeInfo(function, context.CancellationToken).ConvertedType is { } converted
                    && IsExpressionTree(converted, expression))
                {
                    return;
                }

                if (ancestor is QueryExpressionSyntax query
                    && model?.GetTypeInfo(query.FromClause.Expression, context.CancellationToken).Type is { } source
                    && source.AllInterfaces.Any(i => i.Name == "IQueryable" && i.ContainingNamespace?.ToDisplayString() == "System.Linq"))
                {
                    return;
                }
            }

            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.DatabaseFunctionOutsideQuery, invocation.Syntax.GetLocation(), invocation.TargetMethod.Name));
        }

        internal static bool IsExpressionTree(ITypeSymbol? type, INamedTypeSymbol? expression)
            => type is INamedTypeSymbol named && expression is not null && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, expression);
    }
}
