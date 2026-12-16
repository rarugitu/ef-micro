using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Rarugitu.EfMicro.Generator
{
    /// <summary>Turns symbols into the generator's equatable models. Work is bounded by what a context reaches.</summary>
    internal static class ModelExtractor
    {
        private const string UnsafeAccessorAttribute = "System.Runtime.CompilerServices.UnsafeAccessorAttribute";

        public static ContextModel? TryExtractContext(GeneratorSyntaxContext syntaxContext, CancellationToken cancellationToken)
        {
            if (syntaxContext.SemanticModel.GetDeclaredSymbol(syntaxContext.Node, cancellationToken) is not INamedTypeSymbol { TypeKind: TypeKind.Class } symbol
                || !SymbolHelpers.DerivesFromMicroContext(symbol)
                || symbol.IsAbstract
                || symbol.IsGenericType
                || symbol.IsStatic)
            {
                return null;
            }

            // A partial context is found once per declaration with a base list; extract it from the first of those only.
            var firstWithBaseList = symbol.DeclaringSyntaxReferences
                .Select(r => r.GetSyntax(cancellationToken))
                .OfType<ClassDeclarationSyntax>()
                .FirstOrDefault(c => c.BaseList is not null);
            if (firstWithBaseList is not null && firstWithBaseList != syntaxContext.Node)
            {
                return null;
            }

            return ExtractContext(symbol, syntaxContext.SemanticModel.Compilation, cancellationToken);
        }

        public static ContextModel ExtractContext(INamedTypeSymbol context, Compilation compilation, CancellationToken cancellationToken)
        {
            var canUseUnsafeAccessor = compilation.GetTypeByMetadataName(UnsafeAccessorAttribute) is not null;
            var accessible = compilation.IsSymbolAccessibleWithin(context, compilation.Assembly);
            var canRegister = accessible;

            var sets = ImmutableArray.CreateBuilder<SetModel>();
            var roots = new List<ITypeSymbol>();
            var seenSets = new HashSet<string>(StringComparer.Ordinal);
            for (var type = context; type is not null && !SymbolHelpers.IsMicroContext(type); type = type.BaseType)
            {
                foreach (var member in type.GetMembers())
                {
                    if (member is not IPropertySymbol { IsStatic: false, IsIndexer: false } property
                        || SymbolHelpers.MicroSetEntityType(property.Type) is not { } entityType
                        || SymbolHelpers.ContainsErrorType(property.Type)
                        || !seenSets.Add(property.Name))
                    {
                        continue;
                    }

                    roots.Add(entityType);
                    var set = CreateSet(property, entityType, compilation, canUseUnsafeAccessor);
                    if (set is null)
                    {
                        canRegister = false;
                        continue;
                    }

                    sets.Add(set);
                }
            }

            var manuallyApplied = new SortedSet<string>(StringComparer.Ordinal);
            CollectFluentReferences(context, compilation, roots, manuallyApplied, cancellationToken);

            var reachable = CollectReachableTypes(roots, cancellationToken);
            var entities = reachable
                .Select(t => CreateEntity(t, compilation, canUseUnsafeAccessor))
                .OrderBy(e => e.FullyQualifiedName, StringComparer.Ordinal)
                .ToEquatableArray();

            var fullName = SymbolHelpers.FullName(context);
            return new ContextModel(
                fullName,
                SymbolHelpers.SafeIdentifier(fullName),
                context.ToDisplayString(),
                canRegister,
                sets.ToEquatableArray(),
                entities.Select(e => e.FullyQualifiedName).ToEquatableArray(),
                manuallyApplied.ToEquatableArray(),
                entities);
        }

        private static SetModel? CreateSet(IPropertySymbol property, ITypeSymbol entityType, Compilation compilation, bool canUseUnsafeAccessor)
        {
            if (!compilation.IsSymbolAccessibleWithin(property.Type, compilation.Assembly))
            {
                return null; // e.g. MicroSet<PrivateNestedEntity>: the context falls back to reflection
            }

            var declaring = property.ContainingType;
            var canUnsafe = canUseUnsafeAccessor && CanUseUnsafeAccessorOn(declaring, compilation);
            var entityName = SymbolHelpers.FullName(entityType);
            var setTypeName = SymbolHelpers.FullName(property.Type);
            var declaringName = SymbolHelpers.FullName(declaring);

            var backingField = FindBackingField(property);
            if (backingField is not null)
            {
                return canUnsafe
                    ? new SetModel(property.Name, entityName, setTypeName, SetInitKind.BackingField, declaringName, backingField, AccessKind.UnsafeField, string.Empty, AccessKind.UnsafeField, backingField)
                    : null;
            }

            var setter = FindSetter(property);
            if (setter is null)
            {
                return new SetModel(property.Name, entityName, setTypeName, SetInitKind.None, declaringName, null, AccessKind.None, string.Empty, AccessKind.None, null);
            }

            var getterKind = property.GetMethod is { } getter && IsAccessible(getter, compilation) ? AccessKind.Direct : canUnsafe && property.GetMethod is not null ? AccessKind.UnsafeMethod : AccessKind.None;
            var setterKind = !setter.IsInitOnly && IsAccessible(setter, compilation)
                ? AccessKind.Direct
                : canUseUnsafeAccessor && CanUseUnsafeAccessorOn(setter.ContainingType, compilation) ? AccessKind.UnsafeMethod : AccessKind.None;
            if (getterKind == AccessKind.None || setterKind == AccessKind.None || !SymbolEqualityComparer.Default.Equals(setter.ContainingType, declaring))
            {
                return null;
            }

            return new SetModel(property.Name, entityName, setTypeName, SetInitKind.Setter, declaringName, null, getterKind, property.GetMethod!.MetadataName, setterKind, setter.MetadataName);
        }

        /// <summary>Finds <c>Entity&lt;T&gt;()</c>-style roots and <c>ApplyConfiguration(new X())</c> calls in the context's source.</summary>
        private static void CollectFluentReferences(INamedTypeSymbol context, Compilation compilation, List<ITypeSymbol> roots, SortedSet<string> manuallyApplied, CancellationToken cancellationToken)
        {
            foreach (var reference in context.DeclaringSyntaxReferences)
            {
                var node = reference.GetSyntax(cancellationToken);
                SemanticModel? model = null;
                foreach (var descendant in node.DescendantNodes())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    switch (descendant)
                    {
                        case GenericNameSyntax { Identifier.ValueText: "Entity" or "ComplexProperty" or "HasOne" or "HasMany", TypeArgumentList.Arguments.Count: 1 } generic:
                            model ??= compilation.GetSemanticModel(node.SyntaxTree);
                            if (model.GetTypeInfo(generic.TypeArgumentList.Arguments[0], cancellationToken).Type is { } type && !SymbolHelpers.ContainsErrorType(type))
                            {
                                roots.Add(type);
                            }

                            break;

                        case InvocationExpressionSyntax
                        {
                            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ApplyConfiguration" } or GenericNameSyntax { Identifier.ValueText: "ApplyConfiguration" } or IdentifierNameSyntax { Identifier.ValueText: "ApplyConfiguration" },
                            ArgumentList.Arguments.Count: 1,
                        } invocation when invocation.ArgumentList.Arguments[0].Expression is BaseObjectCreationExpressionSyntax creation:
                            model ??= compilation.GetSemanticModel(node.SyntaxTree);
                            if (model.GetTypeInfo(creation, cancellationToken).Type is INamedTypeSymbol created && !SymbolHelpers.ContainsErrorType(created))
                            {
                                manuallyApplied.Add(SymbolHelpers.FullName(created));
                            }

                            break;
                    }
                }
            }
        }

        /// <summary>The entity and complex types reachable from the roots through member types, collections and nullable wrappers.</summary>
        private static List<INamedTypeSymbol> CollectReachableTypes(List<ITypeSymbol> roots, CancellationToken cancellationToken)
        {
            var result = new List<INamedTypeSymbol>();
            var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            var queue = new Queue<ITypeSymbol>(roots);
            while (queue.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var type = SymbolHelpers.Unwrap(queue.Dequeue()).WithNullableAnnotation(NullableAnnotation.None);
                if (!SymbolHelpers.IsMappableCandidate(type) || !seen.Add(type))
                {
                    continue;
                }

                var named = (INamedTypeSymbol)type;
                result.Add(named);
                foreach (var property in SymbolHelpers.GetMappableProperties(named))
                {
                    var memberType = property.Type;
                    if (SymbolHelpers.GetCollectionKind(memberType, out var element) != CollectionKind.None)
                    {
                        queue.Enqueue(element!);
                    }
                    else
                    {
                        queue.Enqueue(memberType);
                    }
                }
            }

            return result;
        }

        private static EntityModel CreateEntity(INamedTypeSymbol type, Compilation compilation, bool canUseUnsafeAccessor)
        {
            var fullName = SymbolHelpers.FullName(type);
            var accessible = compilation.IsSymbolAccessibleWithin(type, compilation.Assembly);
            var complete = SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly);
            var assemblyName = type.ContainingAssembly?.Identity.Name ?? string.Empty;
            if (!accessible)
            {
                return new EntityModel(fullName, SymbolHelpers.TypeOfName(type), SymbolHelpers.ReflectionName(type), assemblyName, type.IsValueType, false, complete,
                    EquatableArray<MemberModel>.Empty, EquatableArray<ConstructorModel>.Empty, false, EquatableArray<string>.Empty);
            }

            var members = ImmutableArray.CreateBuilder<MemberModel>();
            var operators = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var property in SymbolHelpers.GetMappableProperties(type))
            {
                if (CreateMember(type, property, compilation, canUseUnsafeAccessor, complete) is { } member)
                {
                    members.Add(member);
                }

                CollectOperators(property.Type, compilation, operators);
            }

            var constructors = complete ? CreateConstructors(type, compilation, canUseUnsafeAccessor) : null;
            return new EntityModel(
                fullName,
                SymbolHelpers.TypeOfName(type),
                SymbolHelpers.ReflectionName(type),
                assemblyName,
                type.IsValueType,
                true,
                complete,
                members.ToEquatableArray(),
                constructors ?? EquatableArray<ConstructorModel>.Empty,
                constructors is not null,
                operators.ToEquatableArray());
        }

        /// <summary>
        /// User-defined operators of struct member types (e.g. strongly typed ids): expression trees built without a method
        /// (<c>Expression.Equal</c> in FindAsync, decimal-like types) look them up by reflection, which NativeAOT supports only
        /// for methods kept reflectable. Entries are "<c>typeof name|operator name</c>". BCL types are covered by the core.
        /// </summary>
        private static void CollectOperators(ITypeSymbol memberType, Compilation compilation, SortedSet<string> operators)
        {
            if (SymbolHelpers.Unwrap(memberType) is not INamedTypeSymbol { TypeKind: TypeKind.Struct, SpecialType: SpecialType.None, IsGenericType: false } type
                || SymbolHelpers.IsInSystemNamespace(type)
                || SymbolHelpers.ContainsErrorType(type)
                || !compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            {
                return;
            }

            foreach (var member in type.GetMembers())
            {
                if (member is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator } method)
                {
                    operators.Add(SymbolHelpers.TypeOfName(type) + "|" + method.MetadataName);
                }
            }
        }

        private static MemberModel? CreateMember(INamedTypeSymbol type, IPropertySymbol property, Compilation compilation, bool canUseUnsafeAccessor, bool complete)
        {
            var propertyType = property.Type;
            if (property.RefKind != RefKind.None
                || propertyType is IPointerTypeSymbol or IFunctionPointerTypeSymbol
                || propertyType.IsRefLikeType
                || SymbolHelpers.ContainsErrorType(propertyType)
                || !compilation.IsSymbolAccessibleWithin(propertyType, compilation.Assembly))
            {
                return null;
            }

            var declaring = property.ContainingType;
            var getter = property.GetMethod!;
            AccessKind getterKind;
            if (IsAccessible(getter, compilation))
            {
                getterKind = AccessKind.Direct;
            }
            else if (canUseUnsafeAccessor && CanUseUnsafeAccessorOn(declaring, compilation))
            {
                getterKind = AccessKind.UnsafeMethod;
            }
            else
            {
                return null;
            }

            var setterKind = AccessKind.None;
            string? setterName = null;
            var setterDeclaring = declaring;
            var setter = FindSetter(property);
            if (setter is not null)
            {
                setterDeclaring = setter.ContainingType;
                if (!setter.IsInitOnly && IsAccessible(setter, compilation))
                {
                    setterKind = AccessKind.Direct;
                    setterName = property.Name;
                }
                else if (canUseUnsafeAccessor && CanUseUnsafeAccessorOn(setterDeclaring, compilation))
                {
                    setterKind = AccessKind.UnsafeMethod;
                    setterName = setter.MetadataName;
                }
                else
                {
                    return null;
                }
            }
            else if (!complete)
            {
                // Private members of types from other assemblies are invisible here: let the runtime reflect.
                return null;
            }
            else if (FindField(type, property) is { } field)
            {
                setterDeclaring = field.ContainingType;
                if (!field.IsReadOnly && IsAccessible(field, compilation))
                {
                    setterKind = AccessKind.Direct;
                    setterName = field.Name;
                }
                else if (canUseUnsafeAccessor && CanUseUnsafeAccessorOn(setterDeclaring, compilation))
                {
                    setterKind = AccessKind.UnsafeField;
                    setterName = field.MetadataName;
                }
                else
                {
                    return null;
                }
            }

            var collection = SymbolHelpers.GetCollectionKind(propertyType, out var element);
            string? elementName = null;
            if (collection != CollectionKind.None)
            {
                if (element is { IsReferenceType: true } && SymbolHelpers.IsMappableCandidate(element) && compilation.IsSymbolAccessibleWithin(element, compilation.Assembly))
                {
                    elementName = SymbolHelpers.FullName(element.WithNullableAnnotation(NullableAnnotation.None));
                }
                else
                {
                    collection = CollectionKind.None;
                }
            }

            return new MemberModel(
                property.Name,
                SymbolHelpers.FullName(propertyType),
                getterKind,
                getter.MetadataName,
                SymbolHelpers.FullName(declaring),
                setterKind,
                setterName,
                SymbolHelpers.FullName(setterDeclaring),
                GetNullability(property),
                collection,
                elementName);
        }

        private static NullabilityKind GetNullability(IPropertySymbol property)
        {
            if (property.Type.IsValueType)
            {
                return property.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ? NullabilityKind.Nullable : NullabilityKind.NotNull;
            }

            return property.NullableAnnotation switch
            {
                NullableAnnotation.Annotated => NullabilityKind.Nullable,
                NullableAnnotation.NotAnnotated => NullabilityKind.NotNull,
                _ => NullabilityKind.Unknown,
            };
        }

        private static EquatableArray<ConstructorModel>? CreateConstructors(INamedTypeSymbol type, Compilation compilation, bool canUseUnsafeAccessor)
        {
            var hasRequiredMembers = HasRequiredMembers(type);
            var canUnsafe = canUseUnsafeAccessor && CanUseUnsafeAccessorOn(type, compilation);
            var result = ImmutableArray.CreateBuilder<ConstructorModel>();
            foreach (var constructor in type.InstanceConstructors)
            {
                if (type.IsValueType && constructor.IsImplicitlyDeclared && constructor.Parameters.Length == 0)
                {
                    result.Add(new ConstructorModel(EquatableArray<ParameterModel>.Empty, true, false, true));
                    continue;
                }

                if (type.IsRecord && constructor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, type))
                {
                    continue; // the record copy constructor is never a binding candidate
                }

                var parameters = ImmutableArray.CreateBuilder<ParameterModel>();
                foreach (var parameter in constructor.Parameters)
                {
                    if (parameter.RefKind != RefKind.None
                        || parameter.Type is IPointerTypeSymbol or IFunctionPointerTypeSymbol
                        || parameter.Type.IsRefLikeType
                        || SymbolHelpers.ContainsErrorType(parameter.Type)
                        || !compilation.IsSymbolAccessibleWithin(parameter.Type, compilation.Assembly))
                    {
                        return null; // a constructor the generator cannot call: let the runtime choose by reflection
                    }

                    parameters.Add(new ParameterModel(parameter.Name, SymbolHelpers.FullName(parameter.Type), SymbolHelpers.TypeOfName(parameter.Type)));
                }

                var needsUnsafe = !IsAccessible(constructor, compilation)
                                  || (hasRequiredMembers && !SymbolHelpers.HasAttribute(constructor, "System.Diagnostics.CodeAnalysis", "SetsRequiredMembersAttribute"))
                                  || SymbolHelpers.GetAttribute(constructor, "System", "ObsoleteAttribute") is { ConstructorArguments.Length: 2 } obsolete && obsolete.ConstructorArguments[1].Value is true;
                if (needsUnsafe && !canUnsafe)
                {
                    return null;
                }

                result.Add(new ConstructorModel(parameters.ToEquatableArray(), constructor.DeclaredAccessibility == Accessibility.Public, needsUnsafe, false));
            }

            return result.ToEquatableArray();
        }

        private static bool HasRequiredMembers(INamedTypeSymbol type)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                foreach (var member in current.GetMembers())
                {
                    if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static IMethodSymbol? FindSetter(IPropertySymbol property)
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

        /// <summary>The compiler-generated backing field of an auto-property (or a property using <c>field</c>), by name.</summary>
        private static string? FindBackingField(IPropertySymbol property)
        {
            var declaring = property.ContainingType;
            if (declaring.Locations.Any(l => l.IsInSource))
            {
                foreach (var member in declaring.GetMembers())
                {
                    if (member is IFieldSymbol field && SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property))
                    {
                        return field.MetadataName;
                    }
                }

                return null;
            }

            // From metadata: auto-property accessors are marked [CompilerGenerated].
            return property.GetMethod is { } getter && SymbolHelpers.HasAttribute(getter, "System.Runtime.CompilerServices", "CompilerGeneratedAttribute")
                ? $"<{property.Name}>k__BackingField"
                : null;
        }

        /// <summary>The field the runtime would use for a property without a setter (backing field, then _camel, _Name, m_camel).</summary>
        private static IFieldSymbol? FindField(INamedTypeSymbol type, IPropertySymbol property)
        {
            foreach (var member in property.ContainingType.GetMembers())
            {
                if (member is IFieldSymbol { IsStatic: false } field && SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property))
                {
                    return field;
                }
            }

            var name = property.Name;
            var camel = char.ToLowerInvariant(name[0]) + name.Substring(1);
            foreach (var candidate in new[] { "_" + camel, "_" + name, "m_" + camel })
            {
                for (var current = type; current is not null; current = current.BaseType)
                {
                    foreach (var member in current.GetMembers(candidate))
                    {
                        if (member is IFieldSymbol { IsStatic: false, IsConst: false } field
                            && (SymbolEqualityComparer.Default.Equals(current, type) || field.DeclaredAccessibility != Accessibility.Private)
                            && SymbolEqualityComparer.Default.Equals(field.Type.WithNullableAnnotation(NullableAnnotation.None), property.Type.WithNullableAnnotation(NullableAnnotation.None)))
                        {
                            return field;
                        }
                    }
                }
            }

            return null;
        }

        private static bool IsAccessible(ISymbol symbol, Compilation compilation)
            => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal
               && compilation.IsSymbolAccessibleWithin(symbol, compilation.Assembly);

        /// <summary>Whether generated code can name <paramref name="type"/> in an <c>[UnsafeAccessor]</c> signature.</summary>
        private static bool CanUseUnsafeAccessorOn(INamedTypeSymbol type, Compilation compilation)
        {
            if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly) || type.IsGenericType)
            {
                return false;
            }

            for (var containing = type.ContainingType; containing is not null; containing = containing.ContainingType)
            {
                if (containing.IsGenericType)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
