using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Rarugitu.EfMicro.Generator.Analyzers
{
    /// <summary>
    /// Reports <c>IEntityTypeConfiguration&lt;T&gt;</c> classes the source generator cannot apply on its own and that the
    /// assembly does not apply by hand either (EFM1007). A class counts as applied by hand when the compilation creates an
    /// instance of it or passes it to <c>ApplyConfiguration</c> or calls its <c>Configure</c>, in any form.
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class ConfigurationAnalyzer : DiagnosticAnalyzer
    {
        /// <inheritdoc />
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Diagnostics.ConfigurationNotApplied);

        /// <inheritdoc />
        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(start =>
            {
                var candidates = new ConcurrentDictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
                var applied = new ConcurrentDictionary<ITypeSymbol, byte>(SymbolEqualityComparer.Default);
                start.RegisterSymbolAction(symbolContext => Collect(symbolContext, candidates), SymbolKind.NamedType);
                start.RegisterOperationAction(
                    operationContext =>
                    {
                        if (((IObjectCreationOperation)operationContext.Operation).Type is { } created)
                        {
                            applied.TryAdd(created.OriginalDefinition, 0);
                        }
                    },
                    OperationKind.ObjectCreation);
                start.RegisterOperationAction(
                    operationContext =>
                    {
                        var invocation = (IInvocationOperation)operationContext.Operation;
                        switch (invocation.TargetMethod.Name)
                        {
                            case "ApplyConfiguration":
                                foreach (var argument in invocation.Arguments)
                                {
                                    if (UnwrapConversions(argument.Value).Type is { } type)
                                    {
                                        applied.TryAdd(type.OriginalDefinition, 0);
                                    }
                                }

                                break;
                            case "Configure" when invocation.Instance is { } instance && UnwrapConversions(instance).Type is { } configured:
                                applied.TryAdd(configured.OriginalDefinition, 0);
                                break;
                        }
                    },
                    OperationKind.Invocation);
                start.RegisterCompilationEndAction(end =>
                {
                    foreach (var pair in candidates.OrderBy(p => p.Key.ToDisplayString(), System.StringComparer.Ordinal))
                    {
                        if (!applied.ContainsKey(pair.Key) && pair.Key.Locations.FirstOrDefault(l => l.IsInSource) is { } location)
                        {
                            end.ReportDiagnostic(Diagnostic.Create(Diagnostics.ConfigurationNotApplied, location, pair.Key.Name, pair.Value));
                        }
                    }
                });
            });
        }

        private static IOperation UnwrapConversions(IOperation operation)
        {
            while (operation is IConversionOperation conversion)
            {
                operation = conversion.Operand;
            }

            return operation;
        }

        private static void Collect(SymbolAnalysisContext context, ConcurrentDictionary<INamedTypeSymbol, string> candidates)
        {
            var type = (INamedTypeSymbol)context.Symbol;
            if (type.IsAbstract
                || type.TypeKind is not (TypeKind.Class or TypeKind.Struct)
                || !type.AllInterfaces.Any(i => SymbolHelpers.ConfigurationEntityType(i) is not null))
            {
                return;
            }

            string? reason = null;
            if (type.IsGenericType || type.ContainingType?.IsGenericType == true)
            {
                reason = "it is generic";
            }
            else if (SymbolHelpers.IsFileLocal(type))
            {
                reason = "it is file-local, so generated code cannot name it";
            }
            else if (!context.Compilation.IsSymbolAccessibleWithin(type, context.Compilation.Assembly))
            {
                reason = "it is not accessible outside its containing type; make it internal or public";
            }
            else if (type.TypeKind == TypeKind.Class && !type.InstanceConstructors.Any(c => c.Parameters.Length == 0))
            {
                reason = "it has no parameterless constructor";
            }
            else if (SymbolHelpers.HasConstructorWithParameters(type))
            {
                reason = "it has a constructor with parameters, so the application is expected to create it";
            }

            if (reason is not null)
            {
                candidates.TryAdd(type, reason);
            }
        }
    }
}
