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
            var entityTypes = symbol.AllInterfaces
                .Select(SymbolHelpers.ConfigurationEntityType)
                .Where(t => t is not null && !SymbolHelpers.ContainsErrorType(t))
                .Select(t => SymbolHelpers.FullName(t!.WithNullableAnnotation(NullableAnnotation.None)))
                .Distinct()
                .OrderBy(n => n, System.StringComparer.Ordinal)
                .ToEquatableArray();
            if (entityTypes.Count == 0)
            {
                return null;
            }

            var canApply = !symbol.IsAbstract
                           && !symbol.IsGenericType
                           && !symbol.IsStatic
                           && compilation.IsSymbolAccessibleWithin(symbol, compilation.Assembly)
                           && symbol.ContainingType?.IsGenericType != true;
            var useUnsafe = false;
            if (canApply)
            {
                var constructor = symbol.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
                if (constructor is null && symbol.TypeKind != TypeKind.Struct)
                {
                    canApply = false;
                }
                else if (constructor is not null && !(constructor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
                {
                    useUnsafe = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.UnsafeAccessorAttribute") is not null;
                    canApply = useUnsafe;
                }
            }

            return new ConfigurationModel(SymbolHelpers.FullName(symbol), entityTypes, canApply, useUnsafe);
        }
    }
}
