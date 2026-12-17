using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Rarugitu.EfMicro.Generator
{
    /// <summary>Symbol queries shared by the generator and the analyzers. They mirror the runtime's conventions.</summary>
    internal static class SymbolHelpers
    {
        public const string CoreNamespace = "Rarugitu.EfMicro";

        private static readonly SymbolDisplayFormat FullyQualifiedWithNullability =
            SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        /// <summary>A fully qualified name usable in generated code, including nullable reference annotations.</summary>
        public static string FullName(ITypeSymbol type) => type.ToDisplayString(FullyQualifiedWithNullability);

        /// <summary>A fully qualified name usable in <c>typeof(...)</c> (no nullable reference annotations).</summary>
        public static string TypeOfName(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        /// <summary>The runtime name, e.g. <c>Shop.Outer+Inner</c>, for <c>DynamicDependency</c>.</summary>
        public static string ReflectionName(INamedTypeSymbol type)
        {
            var builder = new StringBuilder(type.MetadataName);
            for (var containing = type.ContainingType; containing is not null; containing = containing.ContainingType)
            {
                builder.Insert(0, containing.MetadataName + "+");
            }

            if (type.ContainingNamespace is { IsGlobalNamespace: false } ns)
            {
                builder.Insert(0, ns.ToDisplayString() + ".");
            }

            return builder.ToString();
        }

        /// <summary>
        /// The name of the generic type definition for <c>typeof</c>, e.g. <c>global::Shop.Db&lt;&gt;</c> or
        /// <c>global::Shop.Outer&lt;&gt;.Db</c>.
        /// </summary>
        public static string UnboundTypeOfName(INamedTypeSymbol type)
        {
            var builder = new StringBuilder();
            for (var current = type; current is not null; current = current.ContainingType)
            {
                var part = Escape(current.Name) + (current.Arity > 0 ? "<" + new string(',', current.Arity - 1) + ">" : string.Empty);
                builder.Insert(0, builder.Length == 0 ? part : part + ".");
            }

            var ns = type.ContainingNamespace is { IsGlobalNamespace: false } containing ? containing.ToDisplayString() + "." : string.Empty;
            return "global::" + ns + builder;
        }

        /// <summary>
        /// Whether generated code (another file of the same assembly) can name <paramref name="type"/>: it is accessible to the
        /// assembly, no part of it is a <c>file</c>-local type (G-1), and no part is <c>[Obsolete(error: true)]</c>.
        /// </summary>
        public static bool CanBeNamed(ITypeSymbol type, Compilation compilation)
            => compilation.IsSymbolAccessibleWithin(type, compilation.Assembly) && !ContainsUnnameablePart(type);

        private static bool ContainsUnnameablePart(ITypeSymbol type)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    return ContainsUnnameablePart(array.ElementType);
                case IPointerTypeSymbol pointer:
                    return ContainsUnnameablePart(pointer.PointedAtType);
                case INamedTypeSymbol named:
                    if (named.IsFileLocal || IsObsoleteError(named))
                    {
                        return true;
                    }

                    foreach (var argument in named.TypeArguments)
                    {
                        if (ContainsUnnameablePart(argument))
                        {
                            return true;
                        }
                    }

                    return named.ContainingType is { } containing && ContainsUnnameablePart(containing);
                default:
                    return false;
            }
        }

        /// <summary>Whether <paramref name="type"/> or a containing type is a <c>file</c>-local type.</summary>
        public static bool IsFileLocal(INamedTypeSymbol type)
        {
            for (var current = type; current is not null; current = current.ContainingType)
            {
                if (current.IsFileLocal)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether using <paramref name="symbol"/> is a compile error: <c>[Obsolete(..., error: true)]</c>.</summary>
        public static bool IsObsoleteError(ISymbol symbol)
            => GetAttribute(symbol, "System", "ObsoleteAttribute") is { ConstructorArguments.Length: 2 } obsolete && obsolete.ConstructorArguments[1].Value is true;

        /// <summary>The entity types of the <c>IEntityTypeConfiguration&lt;T&gt;</c> interfaces <paramref name="type"/> is or implements.</summary>
        public static IEnumerable<ITypeSymbol> ConfigurationEntityTypes(ITypeSymbol? type)
        {
            if (type is null)
            {
                yield break;
            }

            if (type is INamedTypeSymbol named && ConfigurationEntityType(named) is { } own)
            {
                yield return own;
            }

            foreach (var @interface in type.AllInterfaces)
            {
                if (ConfigurationEntityType(@interface) is { } entity)
                {
                    yield return entity;
                }
            }
        }

        public static bool IsCoreType(ITypeSymbol? type, string name)
            => type is not null && type.Name == name && type.ContainingNamespace?.ToDisplayString() == CoreNamespace;

        public static bool IsMicroContext(ITypeSymbol? type) => IsCoreType(type, "MicroContext");

        public static bool DerivesFromMicroContext(INamedTypeSymbol type)
        {
            for (var current = type.BaseType; current is not null; current = current.BaseType)
            {
                if (IsMicroContext(current))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The entity type of a <c>MicroSet&lt;T&gt;</c>, or <see langword="null"/>.</summary>
        public static ITypeSymbol? MicroSetEntityType(ITypeSymbol type)
            => type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named && IsCoreType(named.OriginalDefinition, "MicroSet")
                ? named.TypeArguments[0]
                : null;

        /// <summary>The entity type of an <c>IEntityTypeConfiguration&lt;T&gt;</c>, or <see langword="null"/>.</summary>
        public static ITypeSymbol? ConfigurationEntityType(INamedTypeSymbol @interface)
            => @interface is { IsGenericType: true, TypeArguments.Length: 1 } && IsCoreType(@interface.OriginalDefinition, "IEntityTypeConfiguration")
                ? @interface.TypeArguments[0]
                : null;

        public static bool IsInSystemNamespace(ITypeSymbol type)
        {
            var ns = type.ContainingNamespace;
            while (ns is { IsGlobalNamespace: false, ContainingNamespace.IsGlobalNamespace: false })
            {
                ns = ns.ContainingNamespace;
            }

            return ns is { IsGlobalNamespace: false, Name: "System" };
        }

        public static bool ContainsErrorType(ITypeSymbol? type)
        {
            switch (type)
            {
                case null:
                    return true;
                case IErrorTypeSymbol:
                    return true;
                case IArrayTypeSymbol array:
                    return ContainsErrorType(array.ElementType);
                case INamedTypeSymbol named:
                    foreach (var argument in named.TypeArguments)
                    {
                        if (ContainsErrorType(argument))
                        {
                            return true;
                        }
                    }

                    return named.ContainingType is { } containing && ContainsErrorType(containing);
                default:
                    return type.TypeKind == TypeKind.Error;
            }
        }

        /// <summary>Unwraps <c>Nullable&lt;T&gt;</c>.</summary>
        public static ITypeSymbol Unwrap(ITypeSymbol type)
            => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

        /// <summary>
        /// A type the model may map as an entity or complex type: a non-generic, non-abstract class or struct outside the
        /// <c>System</c> namespaces (the runtime's <c>IsEntityCandidate</c>, plus structs for complex types).
        /// </summary>
        public static bool IsMappableCandidate(ITypeSymbol type)
        {
            if (type is not INamedTypeSymbol named
                || (named.TypeKind != TypeKind.Class && named.TypeKind != TypeKind.Struct)
                || named.SpecialType != SpecialType.None
                || named.IsStatic
                || named.IsAbstract
                || named.IsGenericType
                || named.IsRefLikeType
                || named.IsAnonymousType
                || named.IsTupleType
                || named.IsImplicitClass
                || named.IsScriptClass
                || IsInSystemNamespace(named)
                || IsEfMicroAssembly(named.ContainingAssembly)
                || ContainsErrorType(named))
            {
                return false;
            }

            for (var containing = named.ContainingType; containing is not null; containing = containing.ContainingType)
            {
                if (containing.IsGenericType)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Whether the type comes from EF Micro itself (core or a provider), never a user model type.</summary>
        public static bool IsEfMicroAssembly(IAssemblySymbol? assembly)
            => assembly?.Name is CoreNamespace or CoreNamespace + ".SqlServer" or CoreNamespace + ".PostgreSql";

        /// <summary>
        /// Recognizes collection navigation shapes like the runtime's <c>TypeDiscovery.TryGetCollectionElementType</c>.
        /// </summary>
        public static CollectionKind GetCollectionKind(ITypeSymbol type, out ITypeSymbol? elementType)
        {
            elementType = null;
            if (type is IArrayTypeSymbol { Rank: 1 } array)
            {
                if (array.ElementType.SpecialType == SpecialType.System_Byte)
                {
                    return CollectionKind.None;
                }

                elementType = array.ElementType;
                return CollectionKind.Array;
            }

            if (type is not INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named)
            {
                return CollectionKind.None;
            }

            var definition = named.OriginalDefinition;
            var ns = definition.ContainingNamespace?.ToDisplayString();
            var kind = (ns, definition.MetadataName) switch
            {
                ("System.Collections.Generic", "List`1" or "IList`1" or "ICollection`1" or "IEnumerable`1" or "IReadOnlyCollection`1" or "IReadOnlyList`1") => CollectionKind.List,
                ("System.Collections.Generic", "HashSet`1" or "ISet`1" or "IReadOnlySet`1") => CollectionKind.HashSet,
                ("System.Collections.ObjectModel", "Collection`1") => CollectionKind.Collection,
                ("System.Collections.ObjectModel", "ObservableCollection`1") => CollectionKind.ObservableCollection,
                _ => CollectionKind.None,
            };
            if (kind != CollectionKind.None)
            {
                elementType = named.TypeArguments[0];
            }

            return kind;
        }

        /// <summary>The public instance properties with a getter, most-derived first, like <c>Type.GetProperties(Public | Instance)</c>.</summary>
        public static IEnumerable<IPropertySymbol> GetMappableProperties(INamedTypeSymbol type)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object && current.SpecialType != SpecialType.System_ValueType; current = current.BaseType)
            {
                foreach (var member in current.GetMembers())
                {
                    if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public } property
                        && property.GetMethod is not null
                        && property.ExplicitInterfaceImplementations.Length == 0
                        && seen.Add(property.Name))
                    {
                        yield return property;
                    }
                }
            }
        }

        public static bool HasAttribute(ISymbol symbol, string ns, string name)
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
                {
                    if (type.Name == name && type.ContainingNamespace?.ToDisplayString() == ns)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public static AttributeData? GetAttribute(ISymbol symbol, string ns, string name)
            => symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass is { } c && c.Name == name && c.ContainingNamespace?.ToDisplayString() == ns);

        /// <summary>Escapes C# keywords used as identifiers.</summary>
        public static string Escape(string name)
            => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

        /// <summary>A deterministic identifier derived from a fully qualified name.</summary>
        public static string SafeIdentifier(string fullyQualifiedName)
        {
            var name = fullyQualifiedName.StartsWith("global::", StringComparison.Ordinal) ? fullyQualifiedName.Substring(8) : fullyQualifiedName;
            var builder = new StringBuilder(name.Length + 9);
            foreach (var c in name)
            {
                builder.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            }

            // FNV-1a keeps names that sanitize to the same text apart (A.B_C vs A.B.C).
            var hash = 2166136261u;
            foreach (var c in fullyQualifiedName)
            {
                hash = unchecked((hash ^ c) * 16777619u);
            }

            builder.Append('_').Append(hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture));
            return builder.ToString();
        }
    }
}
