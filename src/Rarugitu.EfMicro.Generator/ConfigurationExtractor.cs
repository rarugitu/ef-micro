using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Rarugitu.EfMicro.Generator
{
    /// <summary>Finds <c>IEntityTypeConfiguration&lt;T&gt;</c> implementations (MAP-3), replacing assembly scanning.</summary>
    internal static class ConfigurationExtractor
    {
        public static ConfigurationModel? TryExtract(GeneratorSyntaxContext syntaxContext, CancellationToken cancellationToken)
        {
            if (syntaxContext.SemanticModel.GetDeclaredSymbol(syntaxContext.Node, cancellationToken) is not INamedTypeSymbol symbol
                || symbol.TypeKind is not (TypeKind.Class or TypeKind.Struct))
            {
                return null;
            }

            // Partial types: extract once, from the first declaration with a base list.
            var first = symbol.DeclaringSyntaxReferences
                .Select(r => r.GetSyntax(cancellationToken))
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault(t => t.BaseList is not null);
            if (first is not null && first != syntaxContext.Node)
            {
                return null;
            }

            return Extract(symbol, syntaxContext.SemanticModel.Compilation);
        }

        public static ConfigurationModel? Extract(INamedTypeSymbol symbol, Compilation compilation)
        {
            var entitySymbols = symbol.AllInterfaces
                .Select(SymbolHelpers.ConfigurationEntityType)
                .Where(t => t is not null && !SymbolHelpers.ContainsErrorType(t))
                .Select(t => t!.WithNullableAnnotation(NullableAnnotation.None))
                .ToList();
            if (entitySymbols.Count == 0)
            {
                return null;
            }

            // Entity types generated code cannot name (file-local, private nested) cannot be passed to ApplyConfiguration<T>.
            var entityTypes = entitySymbols
                .Where(t => SymbolHelpers.CanBeNamed(t, compilation))
                .Select(SymbolHelpers.FullName)
                .Distinct()
                .OrderBy(n => n, System.StringComparer.Ordinal)
                .ToEquatableArray();

            var suppressions = new SortedSet<string>(System.StringComparer.Ordinal);
            SymbolHelpers.CollectSuppressions(symbol, suppressions);
            foreach (var entity in entitySymbols)
            {
                SymbolHelpers.CollectSuppressions(entity, suppressions);
            }

            // A class with a constructor that takes parameters is meant to be created by the application (S-2).
            var canApply = !symbol.IsAbstract
                           && !symbol.IsGenericType
                           && !symbol.IsStatic
                           && !SymbolHelpers.HasConstructorWithParameters(symbol)
                           && entityTypes.Count > 0
                           && SymbolHelpers.CanBeNamed(symbol, compilation)
                           && symbol.ContainingType?.IsGenericType != true;
            var useUnsafe = false;
            if (canApply)
            {
                var constructor = symbol.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
                if (constructor is null && symbol.TypeKind != TypeKind.Struct)
                {
                    canApply = false;
                }
                else if (constructor is not null
                         && (!(constructor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal) || SymbolHelpers.IsObsoleteError(constructor)))
                {
                    useUnsafe = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.UnsafeAccessorAttribute") is not null;
                    canApply = useUnsafe;
                }
            }

            if (canApply && symbol.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0) is { } used)
            {
                SymbolHelpers.CollectSuppressions(used, suppressions);
            }

            return new ConfigurationModel(SymbolHelpers.FullName(symbol), entityTypes, canApply, useUnsafe, suppressions.ToEquatableArray());
        }
    }
}
