using System;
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
    /// Reports what the source generator cannot cover for a context, with the same rules the generator uses: contexts and
    /// reachable types it cannot name, which are mapped by reflection (EFM1009), reachable types from other assemblies that
    /// have no generated code of their own (EFM1010), configuration classes it cannot apply to a generic context's
    /// type-parameter entity types (EFM1011), and the ones only the base context in another assembly gets (EFM1013).
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class ContextCoverageAnalyzer : DiagnosticAnalyzer
    {
        /// <inheritdoc />
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
            Diagnostics.MappedByReflection,
            Diagnostics.ForeignTypeMappedByReflection,
            Diagnostics.GenericContextConfigurationsNotApplied,
            Diagnostics.BaseContextConfigurationsNotApplied);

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
                var configurations = new ConcurrentBag<INamedTypeSymbol>();
                start.RegisterSymbolAction(
                    symbolContext =>
                    {
                        var type = (INamedTypeSymbol)symbolContext.Symbol;
                        if (type is { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false } && SymbolHelpers.DerivesFromMicroContext(type))
                        {
                            contexts.Add(type);
                        }

                        if (type.AllInterfaces.Any(i => SymbolHelpers.ConfigurationEntityType(i) is not null))
                        {
                            configurations.Add(type);
                        }
                    },
                    SymbolKind.NamedType);
                var configuring = new ConcurrentDictionary<IAssemblySymbol, byte>(SymbolEqualityComparer.Default);
                start.RegisterOperationAction(
                    operationContext =>
                    {
                        var method = ((IInvocationOperation)operationContext.Operation).TargetMethod;
                        if (method.Name != "OnModelCreating"
                            && ModelExtractor.TakesModelBuilder(method)
                            && !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, operationContext.Compilation.Assembly))
                        {
                            configuring.TryAdd(method.ContainingAssembly, 0);
                        }
                    },
                    OperationKind.Invocation);
                start.RegisterCompilationEndAction(end =>
                {
                    ReportReflectionFallbacks(end, contexts);
                    ReportGenericContexts(end, contexts, configurations);
                    ReportDerivedContexts(end, contexts, configuring);
                });
            });
        }

        private static void ReportReflectionFallbacks(CompilationAnalysisContext context, IEnumerable<INamedTypeSymbol> contexts)
        {
            var compilation = context.Compilation;
            var reported = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var micro in contexts.OrderBy(c => c.ToDisplayString(), StringComparer.Ordinal))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (!SymbolHelpers.CanBeNamed(micro, compilation) && reported.Add(micro))
                {
                    Report(context, micro, "context", UnnameableReason(micro, compilation));
                }

                foreach (var type in ModelExtractor.ReachableTypes(micro, compilation, context.CancellationToken))
                {
                    if (!SymbolHelpers.CanBeNamed(type, compilation))
                    {
                        if (reported.Add(type))
                        {
                            Report(context, type, "type", UnnameableReason(type, compilation));
                        }
                    }
                    else if (IsForeignWithoutGeneratedCode(type, compilation)
                             && reported.Add(type)
                             && micro.Locations.FirstOrDefault(l => l.IsInSource) is { } location)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ForeignTypeMappedByReflection, location, type.ToDisplayString(), type.ContainingAssembly.Identity.Name));
                    }
                }
            }
        }

        /// <summary>
        /// A class declared in another assembly that registers no generated code for it (that assembly's generator emits
        /// <c>Rarugitu.EfMicro.Generated.EntityInfo_*</c> for the types its own contexts reach): this project describes only
        /// its visible members, and the rest falls back to reflection (G-7).
        /// </summary>
        private static bool IsForeignWithoutGeneratedCode(INamedTypeSymbol type, Compilation compilation)
            => type.TypeKind == TypeKind.Class
               && type.ContainingAssembly is { } assembly
               && !SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly)
               && assembly.GetTypeByMetadataName("Rarugitu.EfMicro.Generated.EntityInfo_" + SymbolHelpers.SafeIdentifier(SymbolHelpers.FullName(type))) is null;

        private static string UnnameableReason(INamedTypeSymbol type, Compilation compilation)
        {
            if (SymbolHelpers.IsFileLocal(type))
            {
                return "file-local";
            }

            for (var current = type; current is not null; current = current.ContainingType)
            {
                if (SymbolHelpers.IsObsoleteError(current))
                {
                    return "marked [Obsolete(..., error: true)]";
                }
            }

            return compilation.IsSymbolAccessibleWithin(type, compilation.Assembly) ? "not nameable here" : "a private or protected nested type";
        }

        private static void Report(CompilationAnalysisContext context, INamedTypeSymbol type, string kind, string reason)
        {
            if (type.Locations.FirstOrDefault(l => l.IsInSource) is { } location)
            {
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.MappedByReflection, location, kind, type.ToDisplayString(), reason));
            }
        }

        private static void ReportGenericContexts(CompilationAnalysisContext context, IEnumerable<INamedTypeSymbol> contexts, IEnumerable<INamedTypeSymbol> configurationTypes)
        {
            List<(ConfigurationModel Model, ITypeSymbol[] Entities)>? configurations = null;
            foreach (var micro in contexts.OrderBy(c => c.ToDisplayString(), StringComparer.Ordinal))
            {
                var parameters = ModelExtractor.TypeParameterSetTypes(micro);
                if (parameters.Count == 0 || micro.Locations.FirstOrDefault(l => l.IsInSource) is not { } location)
                {
                    continue;
                }

                configurations ??= configurationTypes
                    .Select(t => (Model: ConfigurationExtractor.Extract(t, context.Compilation), Entities: SymbolHelpers.ConfigurationEntityTypes(t).Distinct(SymbolEqualityComparer.Default).OfType<ITypeSymbol>().ToArray()))
                    .Where(c => c.Model is { CanApply: true })
                    .Select(c => (c.Model!, c.Entities))
                    .ToList();

                var model = ModelExtractor.ExtractContext(micro, context.Compilation, context.CancellationToken);
                var reachable = new HashSet<string>(model.ReachableTypes, StringComparer.Ordinal);
                var manual = new HashSet<string>(model.ManuallyConfiguredEntities, StringComparer.Ordinal);
                var missed = configurations
                    .Where(c => c.Entities.Any(e =>
                    {
                        var name = SymbolHelpers.FullName(e.WithNullableAnnotation(NullableAnnotation.None));
                        return !reachable.Contains(name) && !manual.Contains(name) && parameters.Any(p => Satisfies(e, p, context.Compilation));
                    }))
                    .Select(c => c.Model.FullyQualifiedName.Replace("global::", string.Empty))
                    .OrderBy(n => n, StringComparer.Ordinal)
                    .ToList();
                if (missed.Count > 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        Diagnostics.GenericContextConfigurationsNotApplied,
                        location,
                        micro.ToDisplayString(),
                        string.Join(", ", parameters.Select(p => "'" + p.Name + "'")),
                        string.Join(", ", missed)));
                }
            }
        }

        /// <summary>
        /// Reports contexts whose nearest base context in another assembly had configuration classes applied there, as that
        /// assembly's generated code records, for entity types this project does not configure by hand.
        /// </summary>
        /// <param name="context">The analysis context.</param>
        /// <param name="contexts">The contexts of this compilation.</param>
        /// <param name="configuring">The assemblies with a method this compilation passes a model builder to: it may apply the classes.</param>
        private static void ReportDerivedContexts(CompilationAnalysisContext context, IEnumerable<INamedTypeSymbol> contexts, ConcurrentDictionary<IAssemblySymbol, byte> configuring)
        {
            foreach (var micro in contexts.OrderBy(c => c.ToDisplayString(), StringComparer.Ordinal))
            {
                var origin = micro.BaseType;
                while (origin is not null && SymbolEqualityComparer.Default.Equals(origin.ContainingAssembly, context.Compilation.Assembly))
                {
                    origin = origin.BaseType;
                }

                if (origin?.ContainingAssembly is not { } assembly
                    || configuring.ContainsKey(assembly)
                    || micro.Locations.FirstOrDefault(l => l.IsInSource) is not { } location
                    || assembly.GetTypeByMetadataName(SourceEmitter.ContextInfoMetadataName(SymbolHelpers.SafeIdentifier(SymbolHelpers.FullName(origin.OriginalDefinition)))) is not { } info
                    || info.GetMembers(SourceEmitter.AppliedConfigurationsMethod).OfType<IMethodSymbol>().FirstOrDefault() is not { } applied)
                {
                    continue;
                }

                var manual = new HashSet<string>(ModelExtractor.ExtractContext(micro, context.Compilation, context.CancellationToken).ManuallyConfiguredEntities, StringComparer.Ordinal);
                var missed = new List<string>();
                ITypeSymbol? configuration = null;
                foreach (var parameter in applied.Parameters)
                {
                    if (parameter.Name.StartsWith("configuration", StringComparison.Ordinal))
                    {
                        configuration = parameter.Type;
                    }
                    else if (configuration is not null && !manual.Contains(SymbolHelpers.FullName(parameter.Type.WithNullableAnnotation(NullableAnnotation.None))))
                    {
                        missed.Add(configuration.ToDisplayString());
                        configuration = null;
                    }
                }

                if (missed.Count > 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        Diagnostics.BaseContextConfigurationsNotApplied,
                        location,
                        micro.ToDisplayString(),
                        origin.ToDisplayString(),
                        assembly.Identity.Name,
                        string.Join(", ", missed)));
                }
            }
        }

        /// <summary>Whether <paramref name="type"/> satisfies the constraints of <paramref name="parameter"/> (conservatively).</summary>
        private static bool Satisfies(ITypeSymbol type, ITypeParameterSymbol parameter, Compilation compilation)
        {
            if ((parameter.HasReferenceTypeConstraint && !type.IsReferenceType)
                || ((parameter.HasValueTypeConstraint || parameter.HasUnmanagedTypeConstraint) && !type.IsValueType)
                || (parameter.HasConstructorConstraint && type is INamedTypeSymbol { TypeKind: TypeKind.Class } named
                    && !named.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public)))
            {
                return false;
            }

            foreach (var constraint in parameter.ConstraintTypes)
            {
                if (!ContainsTypeParameter(constraint) && !compilation.HasImplicitConversion(type, constraint))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool ContainsTypeParameter(ITypeSymbol type)
            => type switch
            {
                ITypeParameterSymbol => true,
                IArrayTypeSymbol array => ContainsTypeParameter(array.ElementType),
                INamedTypeSymbol named => named.TypeArguments.Any(ContainsTypeParameter),
                _ => false,
            };
    }
}
