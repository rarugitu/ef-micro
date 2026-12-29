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
        /// <remarks><c>dynamic</c> is <c>object</c>: a call with a <c>dynamic</c> argument would choose the overload at run time.</remarks>
        public static string FullName(ITypeSymbol type)
            => type is IDynamicTypeSymbol
                ? type.NullableAnnotation == NullableAnnotation.Annotated ? "object?" : "object"
                : type.ToDisplayString(FullyQualifiedWithNullability);

        /// <summary>A fully qualified name usable in <c>typeof(...)</c> (no nullable reference annotations).</summary>
        public static string TypeOfName(ITypeSymbol type)
            => type is IDynamicTypeSymbol ? "object" : type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        /// <summary>The runtime name, e.g. <c>Shop.Outer+Inner</c>, for <c>Type.GetType</c>.</summary>
        public static string ReflectionName(INamedTypeSymbol type) => MetadataPath(type, '+');

        /// <summary>
        /// The name <c>[DynamicDependency(memberTypes, typeName, assemblyName)]</c> resolves, e.g. <c>Shop.Outer.Inner</c>:
        /// the trimmer and ILC read nested types separated by '.', not '+' (IL2036, G-3). File-local types keep their
        /// metadata name (<c>&lt;File&gt;F…__Name</c>), which both resolve.
        /// </summary>
        public static string DynamicDependencyName(INamedTypeSymbol type) => MetadataPath(type, '.');

        private static string MetadataPath(INamedTypeSymbol type, char nestedSeparator)
        {
            var builder = new StringBuilder(type.MetadataName);
            for (var containing = type.ContainingType; containing is not null; containing = containing.ContainingType)
            {
                builder.Insert(0, containing.MetadataName + nestedSeparator);
            }

            // Not the display name, which escapes keywords (App.@event).
            for (var ns = type.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
            {
                builder.Insert(0, ns.MetadataName + ".");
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
        /// <summary>Whether a type parameter appears anywhere in the type's name: its type arguments, element types, or containing types.</summary>
        public static bool ContainsTypeParameter(ITypeSymbol type)
            => type switch
            {
                ITypeParameterSymbol => true,
                IArrayTypeSymbol array => ContainsTypeParameter(array.ElementType),
                IPointerTypeSymbol pointer => ContainsTypeParameter(pointer.PointedAtType),
                INamedTypeSymbol named => named.TypeArguments.Any(ContainsTypeParameter) || (named.ContainingType is { } containing && ContainsTypeParameter(containing)),
                _ => false,
            };

        /// <summary>Whether the type declares an instance constructor with parameters (a primary constructor included).</summary>
        public static bool HasConstructorWithParameters(INamedTypeSymbol type)
            => type.InstanceConstructors.Any(c => c.Parameters.Length > 0 && !c.IsImplicitlyDeclared);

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

        /// <summary>
        /// <see cref="CollectSuppressions(ISymbol?, ISet{string})"/> for the base types of <paramref name="type"/>, which
        /// generated accessors name as the declaring type of inherited members, and for the constraint types of generic base
        /// classes, which generic accessor classes repeat (G-1, M-4).
        /// </summary>
        public static void CollectBaseTypeSuppressions(INamedTypeSymbol type, ISet<string> ids)
        {
            for (var baseType = type.BaseType; baseType is not null && baseType.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); baseType = baseType.BaseType)
            {
                CollectSuppressions(baseType, ids);
                for (var current = baseType.OriginalDefinition; current is not null; current = current.ContainingType)
                {
                    foreach (var parameter in current.TypeParameters)
                    {
                        foreach (var constraint in parameter.ConstraintTypes)
                        {
                            CollectSuppressions(constraint, ids);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Adds the IDs of the diagnostics that using <paramref name="symbol"/> reports and that generated code suppresses:
        /// <c>[Experimental("ID")]</c> and <c>[Obsolete(DiagnosticId = "ID")]</c> on the symbol, its accessors, the types it
        /// mentions and their containing types and assemblies (G-1). Plain <c>[Obsolete]</c> (CS0612/CS0618) is always
        /// suppressed; <c>[Obsolete(error: true)]</c> members are never referenced by name.
        /// </summary>
        public static void CollectSuppressions(ISymbol? symbol, ISet<string> ids)
        {
            switch (symbol)
            {
                case null:
                    return;
                case IArrayTypeSymbol array:
                    CollectSuppressions(array.ElementType, ids);
                    return;
                case INamedTypeSymbol named:
                    AddSuppressions(named, ids);
                    foreach (var argument in named.TypeArguments)
                    {
                        CollectSuppressions(argument, ids);
                    }

                    if (named.ContainingType is { } containing)
                    {
                        CollectSuppressions(containing, ids);
                    }
                    else
                    {
                        AddSuppressions(named.ContainingModule, ids);
                        AddSuppressions(named.ContainingAssembly, ids);
                    }

                    return;
                case IPropertySymbol property:
                    AddSuppressions(property, ids);
                    AddSuppressions(property.GetMethod, ids);
                    AddSuppressions(property.SetMethod, ids);
                    CollectSuppressions(property.Type, ids);
                    return;
                case IMethodSymbol method:
                    AddSuppressions(method, ids);
                    foreach (var parameter in method.Parameters)
                    {
                        CollectSuppressions(parameter.Type, ids);
                    }

                    return;
                default:
                    AddSuppressions(symbol, ids);
                    return;
            }
        }

        private static void AddSuppressions(ISymbol? symbol, ISet<string> ids)
        {
            if (symbol is null)
            {
                return;
            }

            foreach (var attribute in symbol.GetAttributes())
            {
                var type = attribute.AttributeClass;
                string? id = null;
                if (type is { Name: "ExperimentalAttribute" } && type.ContainingNamespace?.ToDisplayString() == "System.Diagnostics.CodeAnalysis")
                {
                    id = attribute.ConstructorArguments.FirstOrDefault().Value as string;
                }
                else if (type is { Name: "ObsoleteAttribute" } && type.ContainingNamespace?.ToDisplayString() == "System")
                {
                    id = attribute.NamedArguments.FirstOrDefault(a => a.Key == "DiagnosticId").Value.Value as string;
                }

                if (id is { Length: > 0 } && SyntaxFacts.IsValidIdentifier(id))
                {
                    ids.Add(id);
                }
            }
        }

        /// <summary>Whether the property is excluded from the model by <c>[NotMapped]</c>: no accessors are generated for it (G-1).</summary>
        public static bool IsNotMapped(IPropertySymbol property)
            => HasInheritedAttribute(property, "System.ComponentModel.DataAnnotations.Schema", "NotMappedAttribute");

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

        /// <summary>The property's setter or init accessor; for an override that redeclares only the getter, the overridden declaration's.</summary>
        public static IMethodSymbol? FindSetter(IPropertySymbol property)
        {
            for (var current = property; current is not null; current = current.OverriddenProperty)
            {
                if (current.SetMethod is { } setter)
                {
                    return setter;
                }
            }

            return null;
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

        /// <summary>Like <see cref="HasAttribute"/>, also on base types and overridden properties, where the runtime finds attributes too.</summary>
        public static bool HasInheritedAttribute(ISymbol symbol, string ns, string name) => Declarations(symbol).Any(s => HasAttribute(s, ns, name));

        /// <summary>Like <see cref="GetAttribute"/>, also on base types and overridden properties; the most derived one wins.</summary>
        public static AttributeData? GetInheritedAttribute(ISymbol symbol, string ns, string name)
            => Declarations(symbol).Select(s => GetAttribute(s, ns, name)).FirstOrDefault(a => a is not null);

        private static IEnumerable<ISymbol> Declarations(ISymbol symbol)
        {
            for (var current = symbol; current is not null; current = current is INamedTypeSymbol type ? type.BaseType : (current as IPropertySymbol)?.OverriddenProperty)
            {
                yield return current;
            }
        }

        /// <summary>Escapes C# keywords used as identifiers.</summary>
        public static string Escape(string name)
            => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

        /// <summary>The longest name part <see cref="SafeIdentifier"/> keeps; file names (hint names) must stay well under 255 bytes.</summary>
        private const int MaxIdentifierNameLength = 80;

        /// <summary>
        /// A deterministic identifier derived from a fully qualified name, for generated class and file (hint) names. Long
        /// names keep only their last <see cref="MaxIdentifierNameLength"/> characters (the type's own name), so files
        /// written with <c>EmitCompilerGeneratedFiles</c> stay within file name limits (G-1); the hash of the full name
        /// keeps them apart.
        /// </summary>
        public static string SafeIdentifier(string fullyQualifiedName)
        {
            var name = fullyQualifiedName.StartsWith("global::", StringComparison.Ordinal) ? fullyQualifiedName.Substring(8) : fullyQualifiedName;
            if (name.Length > MaxIdentifierNameLength)
            {
                name = name.Substring(name.Length - MaxIdentifierNameLength);
            }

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
