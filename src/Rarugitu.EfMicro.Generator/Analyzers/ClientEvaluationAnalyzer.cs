using System;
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
    /// Finds code in a query's results that has no SQL translation, so it could only run on the client (EFM1012, QRY-8). An
    /// error, unless the query calls <c>AllowClientEvaluation()</c>; a warning when the project property
    /// <c>EfMicroAllowClientEvaluation</c> allows it.
    /// </summary>
    /// <remarks>
    /// The run-time check is the complete one: it rejects every query that needs client code and may not run any. The
    /// analyzer moves what the source alone shows to the build, and must not report a query that runs. So it looks only at
    /// queries it can trace to a <c>MicroSet</c>, at the parts of a projection the rest of the query reads
    /// (<see cref="ClientCodeFinder"/>), and at members that no provider translates (<see cref="Translations"/>).
    /// </remarks>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class ClientEvaluationAnalyzer : DiagnosticAnalyzer
    {
        private const string AllowedProperty = "build_property.EfMicroAllowClientEvaluation";

        /// <inheritdoc />
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
            ImmutableArray.Create(Diagnostics.ClientEvaluation, Diagnostics.DelegateInQuery);

        /// <inheritdoc />
        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(start =>
            {
                if (QueryOperations.Create(start.Compilation) is not { } queries)
                {
                    return;
                }

                var allowed = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue(AllowedProperty, out var value)
                              && string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
                var severity = allowed ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error;
                start.RegisterOperationAction(c => Analyze(c, queries, severity), OperationKind.Invocation);
            });
        }

        private static void Analyze(OperationAnalysisContext context, QueryOperations queries, DiagnosticSeverity severity)
        {
            var call = (IInvocationOperation)context.Operation;
            if (queries.IsQueryOperator(call))
            {
                if (queries.IsWholeQuery(call) && queries.IsMicroQuery(call) && !queries.AllowsClientEvaluation(call))
                {
                    new ClientCodeFinder(queries, Report).VisitQuery(call);
                }
            }
            else if (queries.RunsQueryWithDelegate(call, out var query) && !queries.IsInsideQuery(call) && queries.IsMicroQuery(query) && !queries.AllowsClientEvaluation(query))
            {
                var location = call.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } ? access.Name.GetLocation() : call.Syntax.GetLocation();
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.DelegateInQuery, location, severity, null, null, Text(call.Syntax)));
            }

            void Report(IOperation code)
                => context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ClientEvaluation, code.Syntax.GetLocation(), severity, null, null, Text(code.Syntax)));
        }

        /// <summary>The code on one line, shortened.</summary>
        private static string Text(SyntaxNode syntax)
        {
            const int max = 100;
            var text = string.Join(" ", syntax.ToString().Split(default(char[]), StringSplitOptions.RemoveEmptyEntries));
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }
    }

    /// <summary>Recognizes EF Micro queries in the operation tree of a method.</summary>
    internal sealed class QueryOperations
    {
        private readonly INamedTypeSymbol _extensions;
        private readonly INamedTypeSymbol? _queryable;
        private readonly INamedTypeSymbol? _enumerable;
        private readonly INamedTypeSymbol? _expression;

        private QueryOperations(INamedTypeSymbol extensions, Compilation compilation)
        {
            _extensions = extensions;
            _queryable = compilation.GetTypeByMetadataName("System.Linq.Queryable");
            _enumerable = compilation.GetTypeByMetadataName("System.Linq.Enumerable");
            _expression = compilation.GetTypeByMetadataName("System.Linq.Expressions.Expression`1");
        }

        public static QueryOperations? Create(Compilation compilation)
            => compilation.GetTypeByMetadataName("Rarugitu.EfMicro.MicroQueryableExtensions") is { } extensions ? new QueryOperations(extensions, compilation) : null;

        /// <summary>An operator of <c>Queryable</c> or <c>MicroQueryableExtensions</c>.</summary>
        public bool IsQueryOperator(IInvocationOperation call) => QueryAnalyzer.IsQueryOperator(call, _extensions, _queryable);

        /// <summary>A query operator, or the LINQ to Objects operators a lambda applies to navigations (<c>c.Orders.Select(...)</c>).</summary>
        public bool IsLinqOperator(IInvocationOperation call) => IsQueryOperator(call) || IsEnumerableOperator(call);

        private bool IsEnumerableOperator(IInvocationOperation call)
            => call.TargetMethod.IsExtensionMethod && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, _enumerable);

        private bool IsAllowClientEvaluation(IOperation operation)
            => operation is IInvocationOperation { TargetMethod.Name: "AllowClientEvaluation" } call && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, _extensions);

        /// <summary>The operator's source: its first argument, without conversions.</summary>
        public static IOperation? Source(IInvocationOperation call) => Unwrap(call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value);

        public static IOperation? Unwrap(IOperation? operation)
        {
            while (true)
            {
                switch (operation)
                {
                    case IConversionOperation conversion:
                        operation = conversion.Operand;
                        break;
                    case ITranslatedQueryOperation query:
                        operation = query.Operation;
                        break;
                    default:
                        return operation;
                }
            }
        }

        private static IOperation? UnwrappedParent(IOperation operation)
        {
            var parent = operation.Parent;
            while (parent is IConversionOperation or ITranslatedQueryOperation)
            {
                parent = parent.Parent;
            }

            return parent;
        }

        /// <summary>
        /// What uses the value of <paramref name="operation"/>, also when <c>?:</c>, <c>??</c> or <c>switch</c> choose between it and
        /// another value.
        /// </summary>
        public static IOperation? User(IOperation operation)
        {
            while (true)
            {
                switch (operation.Parent)
                {
                    case IConversionOperation or ITranslatedQueryOperation:
                    case IConditionalOperation conditional when operation != conditional.Condition:
                    case ICoalesceOperation:
                    case ISwitchExpressionArmOperation arm when operation == arm.Value:
                    case ISwitchExpressionOperation choice when operation != choice.Value:
                        operation = operation.Parent;
                        break;
                    default:
                        return operation.Parent;
                }
            }
        }

        /// <summary>The values <c>?:</c>, <c>??</c> and <c>switch</c> choose between, without <see langword="null"/>; any other operation is its only value.</summary>
        private static IEnumerable<IOperation> Choices(IOperation? operation)
        {
            operation = Unwrap(operation);
            return operation switch
            {
                null or { ConstantValue: { HasValue: true, Value: null } } => Enumerable.Empty<IOperation>(),
                IConditionalOperation conditional => Choices(conditional.WhenTrue).Concat(Choices(conditional.WhenFalse)),
                ICoalesceOperation coalesce => Choices(coalesce.Value).Concat(Choices(coalesce.WhenNull)),
                ISwitchExpressionOperation choice => choice.Arms.SelectMany(a => Choices(a.Value)),
                _ => new[] { operation },
            };
        }

        /// <summary>Whether <paramref name="call"/> is the last operator of a query that is not a part of another query.</summary>
        public bool IsWholeQuery(IInvocationOperation call)
            => !(UnwrappedParent(call) is IArgumentOperation { Parent: IInvocationOperation outer } && IsQueryOperator(outer)) && !IsInsideQuery(call);

        /// <summary>Whether <paramref name="operation"/> is in a lambda of a query, which is analyzed with that query.</summary>
        public bool IsInsideQuery(IOperation operation)
        {
            for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is IAnonymousFunctionOperation { Parent: IConversionOperation lambda } && QueryAnalyzer.IsExpressionTree(lambda.Type, _expression)
                    && lambda.Parent is IArgumentOperation { Parent: IInvocationOperation call } && IsQueryOperator(call))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Whether <paramref name="call"/> is LINQ to Objects over a query only because it takes a delegate
        /// (<c>db.Orders.Where(filter)</c> with a <c>Func</c>): C# converts the query to <c>IEnumerable</c> silently.
        /// Operators that load the rows into a collection take delegates on purpose.
        /// </summary>
        public bool RunsQueryWithDelegate(IInvocationOperation call, out IOperation query)
        {
            query = call;
            if (!IsEnumerableOperator(call) || call.TargetMethod.Name is "ToDictionary" or "ToLookup" or "ToHashSet"
                || !call.TargetMethod.Parameters.Skip(1).Any(p => p.Type.TypeKind == TypeKind.Delegate)
                || call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value is not IConversionOperation { IsImplicit: true } source
                || !QueryAnalyzer.IsQueryable(source.Operand.Type))
            {
                return false;
            }

            query = source.Operand;
            return true;
        }

        /// <summary>
        /// Whether a query surely runs with EF Micro: it starts at a <c>MicroSet</c>, uses an operator only EF Micro has, or
        /// starts at a local variable that only such queries are assigned to.
        /// </summary>
        public bool IsMicroQuery(IOperation query) => IsMicroQuery(query, new HashSet<ISymbol>(SymbolEqualityComparer.Default));

        private bool IsMicroQuery(IOperation? query, HashSet<ISymbol> locals)
        {
            query = Unwrap(query);
            while (query is IInvocationOperation call && IsQueryOperator(call))
            {
                if (SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, _extensions))
                {
                    return true;
                }

                query = Source(call);
            }

            if (query is ILocalReferenceOperation { Local: var local } reference)
            {
                // A value built from the variable itself (q = q.Where(...)) says nothing new.
                return !locals.Add(local) || (Values(reference) is { Count: > 0 } values && values.All(v => IsMicroQuery(v, locals)));
            }

            if (query is IConditionalOperation or ICoalesceOperation or ISwitchExpressionOperation)
            {
                return Choices(query).ToList() is { Count: > 0 } choices && choices.All(c => IsMicroQuery(c, locals));
            }

            return query?.Type is { } type && SymbolHelpers.MicroSetEntityType(type) is not null;
        }

        /// <summary>
        /// Whether <c>AllowClientEvaluation()</c> is called anywhere in the query, in the expression around it, or on the
        /// local variable it starts from or is assigned to.
        /// </summary>
        public bool AllowsClientEvaluation(IOperation query)
        {
            if (Allows(query, new HashSet<ISymbol>(SymbolEqualityComparer.Default)))
            {
                return true;
            }

            for (var parent = User(query); parent is IArgumentOperation or IInvocationOperation; parent = User(parent))
            {
                if (IsAllowClientEvaluation(parent))
                {
                    return true;
                }
            }

            return AssignedVariable(query) is { } variable
                   && Root(query).Descendants().Any(o => IsAllowClientEvaluation(o) && o.Descendants().Any(d => IsReference(d, variable)));
        }

        private bool Allows(IOperation query, HashSet<ISymbol> locals)
            => query.DescendantsAndSelf().Any(o => IsAllowClientEvaluation(o)
                                                   || (o is ILocalReferenceOperation { Local: var local } reference && QueryAnalyzer.IsQueryable(local.Type)
                                                       && locals.Add(local) && Values(reference).Any(v => Allows(v, locals))));

        /// <summary>The local variable or parameter <paramref name="query"/> is assigned to, or <see langword="null"/>.</summary>
        public static ISymbol? AssignedVariable(IOperation query)
            => User(query) switch
            {
                IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator } => declarator.Symbol,
                IAssignmentOperation { Target: ILocalReferenceOperation target } => target.Local,
                IAssignmentOperation { Target: IParameterReferenceOperation target } => target.Parameter,
                _ => null,
            };

        /// <summary>The uses of <paramref name="variable"/>, without the assignments to it.</summary>
        public static IEnumerable<IOperation> Uses(ISymbol variable, IOperation anywhere)
            => Root(anywhere).Descendants().Where(o => IsReference(o, variable) && !(o.Parent is IAssignmentOperation assignment && assignment.Target == o));

        /// <summary>
        /// The types of the objects a query and the local variables it reads create, or <see langword="null"/> when it starts
        /// from something else than a set, such as the result of a method, which could create any type.
        /// </summary>
        public HashSet<ITypeSymbol>? CreatedTypes(IOperation query)
        {
            var types = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            return Add(query, new HashSet<ISymbol>(SymbolEqualityComparer.Default)) ? types : null;

            bool Add(IOperation part, HashSet<ISymbol> locals)
            {
                types.UnionWith(part.DescendantsAndSelf().OfType<IObjectCreationOperation>().Select(c => c.Type).OfType<ITypeSymbol>());
                return Choices(part).All(source =>
                {
                    while (source is IInvocationOperation call && IsLinqOperator(call) && Source(call) is { } previous)
                    {
                        source = previous;
                    }

                    return source switch
                    {
                        ILocalReferenceOperation reference => !locals.Add(reference.Local) || Values(reference).All(v => Add(v, locals)),
                        IConditionalOperation or ICoalesceOperation or ISwitchExpressionOperation => Choices(source).All(c => Add(c, locals)),
                        _ => SymbolHelpers.MicroSetEntityType(source.Type!) is not null,
                    };
                });
            }
        }

        /// <summary>The values assigned to the local variable <paramref name="reference"/> reads.</summary>
        private static List<IOperation> Values(ILocalReferenceOperation reference)
        {
            var values = new List<IOperation>();
            foreach (var operation in Root(reference).Descendants())
            {
                switch (operation)
                {
                    case IVariableDeclaratorOperation declarator when SymbolEqualityComparer.Default.Equals(declarator.Symbol, reference.Local)
                                                                      && declarator.GetVariableInitializer() is { } initializer:
                        values.Add(initializer.Value);
                        break;
                    case IAssignmentOperation assignment when IsReference(assignment.Target, reference.Local):
                        values.Add(assignment.Value);
                        break;
                }
            }

            return values;
        }

        private static bool IsReference(IOperation operation, ISymbol variable)
            => SymbolEqualityComparer.Default.Equals((operation as ILocalReferenceOperation)?.Local ?? (ISymbol?)(operation as IParameterReferenceOperation)?.Parameter, variable);

        private static IOperation Root(IOperation operation)
        {
            while (operation.Parent is { } parent)
            {
                operation = parent;
            }

            return operation;
        }

        /// <summary>The last operator of the query that starts at <paramref name="source"/>, or <see langword="null"/> when no operator follows.</summary>
        public IInvocationOperation? QueryFrom(IOperation source)
        {
            IInvocationOperation? last = null;
            while (User(source) is IArgumentOperation { Parameter.Ordinal: 0, Parent: IInvocationOperation call } && IsLinqOperator(call))
            {
                source = last = call;
            }

            return last;
        }
    }
}
