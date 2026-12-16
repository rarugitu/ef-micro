using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Rarugitu.EfMicro.Generator.Analyzers
{
    /// <summary>Reports <c>IEntityTypeConfiguration&lt;T&gt;</c> classes the source generator cannot apply on its own (EFM1007).</summary>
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
            context.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
        }

        private static void Analyze(SymbolAnalysisContext context)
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
            else if (!context.Compilation.IsSymbolAccessibleWithin(type, context.Compilation.Assembly))
            {
                reason = "it is not accessible outside its containing type; make it internal or public";
            }
            else if (type.TypeKind == TypeKind.Class && !type.InstanceConstructors.Any(c => c.Parameters.Length == 0))
            {
                reason = "it has no parameterless constructor";
            }

            if (reason is not null && type.Locations.FirstOrDefault(l => l.IsInSource) is { } location)
            {
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ConfigurationNotApplied, location, type.Name, reason));
            }
        }
    }
}
