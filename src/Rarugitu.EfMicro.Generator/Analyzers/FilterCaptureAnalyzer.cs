using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Rarugitu.EfMicro.Generator.Analyzers
{
    /// <summary>
    /// Reports a query filter that captures a value without reading it through the context (EFM1014, FLT-3): the model is
    /// built once, so every context would use the value of the first one. The model builder checks every filter; this
    /// reports the ones that are certain in the source.
    /// </summary>
    /// <remarks>
    /// An object whose static type is an interface may be the context itself, which is read per instance. It is reported only
    /// when the project has a context and none implements the interface. Captured queries become part of the filter.
    /// </remarks>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class FilterCaptureAnalyzer : DiagnosticAnalyzer
    {
        /// <inheritdoc />
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Diagnostics.FilterCapturesValue);

        /// <inheritdoc />
        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(start =>
            {
                if (start.Compilation.GetTypeByMetadataName("Rarugitu.EfMicro.MicroContext") is null)
                {
                    return;
                }

                var contexts = new ConcurrentBag<INamedTypeSymbol>();
                var captures = new ConcurrentBag<Capture>();
                start.RegisterSymbolAction(
                    symbolContext =>
                    {
                        if (symbolContext.Symbol is INamedTypeSymbol type && SymbolHelpers.DerivesFromMicroContext(type))
                        {
                            contexts.Add(type);
                        }
                    },
                    SymbolKind.NamedType);
                start.RegisterOperationAction(operationContext => FindCaptures((IInvocationOperation)operationContext.Operation, captures), OperationKind.Invocation);
                start.RegisterCompilationEndAction(end =>
                {
                    foreach (var capture in captures)
                    {
                        if (capture.Interfaces.Count == 0 || (!contexts.IsEmpty && !capture.Interfaces.Any(i => contexts.Any(c => Implements(c, i)))))
                        {
                            end.ReportDiagnostic(Diagnostic.Create(Diagnostics.FilterCapturesValue, capture.Syntax.GetLocation(), capture.Syntax.ToString()));
                        }
                    }
                });
            });
        }

        private static void FindCaptures(IInvocationOperation call, ConcurrentBag<Capture> captures)
        {
            if (call.TargetMethod.Name != "HasQueryFilter"
                || !SymbolHelpers.IsCoreType(call.TargetMethod.ContainingType, "EntityTypeBuilder")
                || call.Arguments.FirstOrDefault(a => a.Parameter?.Name == "filter")?.Value is not { } value)
            {
                return;
            }

            while (value is IConversionOperation conversion)
            {
                value = conversion.Operand;
            }

            if ((value is IDelegateCreationOperation creation ? creation.Target : value) is not IAnonymousFunctionOperation filter)
            {
                return;
            }

            foreach (var operation in filter.Body.Descendants())
            {
                if (IsCaptured(operation, filter) && !IsShared(operation, filter) && Chain(operation) is { } capture)
                {
                    captures.Add(capture);
                }
            }
        }

        /// <summary>A variable, a parameter or <c>this</c> from outside the filter. What belongs to the context is read per instance.</summary>
        private static bool IsCaptured(IOperation operation, IAnonymousFunctionOperation filter)
            => !operation.ConstantValue.HasValue && operation.Parent is not INameOfOperation && operation switch
            {
                ILocalReferenceOperation local => !IsDeclaredIn(local.Local, filter),

                // The parameter of a context's primary constructor is a field of the context.
                IParameterReferenceOperation parameter => !IsDeclaredIn(parameter.Parameter, filter)
                    && !(parameter.Parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor && SymbolHelpers.DerivesFromMicroContext(constructor.ContainingType)),
                IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } => true,
                _ => false,
            };

        private static bool IsDeclaredIn(ISymbol symbol, IAnonymousFunctionOperation filter)
            => symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == filter.Syntax.SyntaxTree && filter.Syntax.Span.Contains(r.Span));

        private static bool IsShared(IOperation operation, IAnonymousFunctionOperation filter)
        {
            for (var current = operation.Parent; current is not null && current != filter; current = current.Parent)
            {
                if (current is IInvocationOperation { TargetMethod: { Name: "Shared" } method } && SymbolHelpers.IsCoreType(method.ContainingType, "MicroFilter"))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>What is read of a captured object, <c>holder.Tenant.Id</c>, or <see langword="null"/> when it may be a context or a query.</summary>
        private static Capture? Chain(IOperation operation)
        {
            var interfaces = new List<INamedTypeSymbol>();
            while (true)
            {
                if (MayBeContextOrQuery(operation.Type))
                {
                    return null;
                }

                if (operation.Type is INamedTypeSymbol { TypeKind: TypeKind.Interface } type)
                {
                    interfaces.Add(type);
                }

                var parent = operation.Parent;
                while (parent is IConversionOperation)
                {
                    parent = parent.Parent;
                }

                switch (parent)
                {
                    case IMemberReferenceOperation member when Unwrap(member.Instance) == operation:
                        operation = member;
                        break;
                    case IInvocationOperation call when Unwrap(call.Instance) == operation && operation is IInstanceReferenceOperation:
                        return new Capture(call.Syntax, interfaces);
                    default:
                        return new Capture(operation.Syntax, interfaces);
                }
            }
        }

        private static bool MayBeContextOrQuery(ITypeSymbol? type)
            => type is null or IDynamicTypeSymbol or ITypeParameterSymbol or { SpecialType: SpecialType.System_Object }
               || (type is INamedTypeSymbol named && SymbolHelpers.DerivesFromMicroContext(named))
               || QueryAnalyzer.IsQueryable(type);

        private static IOperation? Unwrap(IOperation? operation)
        {
            while (operation is IConversionOperation conversion)
            {
                operation = conversion.Operand;
            }

            return operation;
        }

        private static bool Implements(INamedTypeSymbol context, INamedTypeSymbol type)
            => context.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, type.OriginalDefinition));

        private sealed class Capture(SyntaxNode syntax, List<INamedTypeSymbol> interfaces)
        {
            public SyntaxNode Syntax { get; } = syntax;

            /// <summary>The interfaces on the way that a context could implement.</summary>
            public List<INamedTypeSymbol> Interfaces { get; } = interfaces;
        }
    }
}
