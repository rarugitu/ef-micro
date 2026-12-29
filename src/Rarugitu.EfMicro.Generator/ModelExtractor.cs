using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Rarugitu.EfMicro.Generator
{
    /// <summary>Turns symbols into the generator's equatable models. Work is bounded by what a context reaches.</summary>
    internal static class ModelExtractor
    {
        private const string UnsafeAccessorAttribute = "System.Runtime.CompilerServices.UnsafeAccessorAttribute";

        public static ContextModel? TryExtractContext(GeneratorSyntaxContext syntaxContext, CancellationToken cancellationToken)
        {
            // Generic contexts are extracted too: their reachable types get generated code and their configuration
            // classes are registered for the generic type definition (S-2), but the context itself is not registered.
            if (syntaxContext.SemanticModel.GetDeclaredSymbol(syntaxContext.Node, cancellationToken) is not INamedTypeSymbol { TypeKind: TypeKind.Class } symbol
                || !SymbolHelpers.DerivesFromMicroContext(symbol)
                || symbol.IsAbstract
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
            var nameable = SymbolHelpers.CanBeNamed(context, compilation);
            var generic = IsGeneric(context);
            var canRegister = nameable && !generic;

            var sets = ImmutableArray.CreateBuilder<SetModel>();
            var roots = new List<ITypeSymbol>();
            var seenSets = new HashSet<string>(StringComparer.Ordinal);
            var setProperties = new List<IPropertySymbol>();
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
                    setProperties.Add(property);
                    var set = CreateSet(property, entityType, compilation, canUseUnsafeAccessor);
                    if (set is null)
                    {
                        canRegister = false;
                        continue;
                    }

                    sets.Add(set);
                }
            }

            var manuallyConfigured = new SortedSet<string>(StringComparer.Ordinal);
            CollectFluentReferences(context, compilation, roots, manuallyConfigured, cancellationToken);

            var reachable = CollectReachableTypes(roots, cancellationToken);
            var entities = reachable
                .Select(t => CreateEntity(t, compilation, canUseUnsafeAccessor))
                .OrderBy(e => e.FullyQualifiedName, StringComparer.Ordinal)
                .ToEquatableArray();

            var fullName = SymbolHelpers.FullName(context);
            string? typeExpression = null;
            if (nameable)
            {
                typeExpression = "typeof(" + (generic ? SymbolHelpers.UnboundTypeOfName(context) : SymbolHelpers.TypeOfName(context)) + ")";
            }

            var suppressions = new SortedSet<string>(StringComparer.Ordinal);
            SymbolHelpers.CollectSuppressions(context, suppressions);
            SymbolHelpers.CollectBaseTypeSuppressions(context, suppressions); // accessors of sets declared in base contexts
            foreach (var root in roots)
            {
                SymbolHelpers.CollectSuppressions(root, suppressions);
            }

            foreach (var property in setProperties)
            {
                SymbolHelpers.CollectSuppressions(property, suppressions);
            }

            return new ContextModel(
                fullName,
                SymbolHelpers.SafeIdentifier(fullName),
                context.ToDisplayString(),
                canRegister,
                typeExpression,
                SymbolHelpers.ReflectionName(context),
                canRegister ? sets.ToEquatableArray() : EquatableArray<SetModel>.Empty,
                entities.Select(e => e.FullyQualifiedName).ToEquatableArray(),
                manuallyConfigured.ToEquatableArray(),
                entities,
                suppressions.ToEquatableArray());
        }

        /// <summary>
        /// The entity and complex types a context reaches, as the generator sees them (sets, <c>Entity&lt;T&gt;()</c>-style
        /// references, and what their members reach). Used by the analyzers that report what the generator cannot cover.
        /// </summary>
        public static List<INamedTypeSymbol> ReachableTypes(INamedTypeSymbol context, Compilation compilation, CancellationToken cancellationToken)
        {
            var roots = new List<ITypeSymbol>();
            for (var type = context; type is not null && !SymbolHelpers.IsMicroContext(type); type = type.BaseType)
            {
                foreach (var member in type.GetMembers())
                {
                    if (member is IPropertySymbol { IsStatic: false, IsIndexer: false } property
                        && SymbolHelpers.MicroSetEntityType(property.Type) is { } entityType
                        && !SymbolHelpers.ContainsErrorType(property.Type))
                    {
                        roots.Add(entityType);
                    }
                }
            }

            CollectFluentReferences(context, compilation, roots, new SortedSet<string>(StringComparer.Ordinal), cancellationToken);
            return CollectReachableTypes(roots, cancellationToken);
        }

        /// <summary>
        /// The type parameters of a generic context (or of its containing types) used as the entity type of a
        /// <c>MicroSet&lt;T&gt;</c> property: their entity types are known only at run time.
        /// </summary>
        public static List<ITypeParameterSymbol> TypeParameterSetTypes(INamedTypeSymbol context)
        {
            var result = new List<ITypeParameterSymbol>();
            for (var type = context; type is not null && !SymbolHelpers.IsMicroContext(type); type = type.BaseType)
            {
                foreach (var member in type.GetMembers())
                {
                    if (member is IPropertySymbol { IsStatic: false, IsIndexer: false } property
                        && SymbolHelpers.MicroSetEntityType(property.Type) is ITypeParameterSymbol parameter
                        && !result.Contains(parameter, SymbolEqualityComparer.Default))
                    {
                        result.Add(parameter);
                    }
                }
            }

            return result;
        }

        /// <summary>Whether the type or a containing type has type parameters.</summary>
        private static bool IsGeneric(INamedTypeSymbol type)
        {
            for (var current = type; current is not null; current = current.ContainingType)
            {
                if (current.Arity > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static SetModel? CreateSet(IPropertySymbol property, ITypeSymbol entityType, Compilation compilation, bool canUseUnsafeAccessor)
        {
            if (!SymbolHelpers.CanBeNamed(property.Type, compilation))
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

            var setter = SymbolHelpers.FindSetter(property);
            if (setter is null)
            {
                return new SetModel(property.Name, entityName, setTypeName, SetInitKind.None, declaringName, null, AccessKind.None, string.Empty, AccessKind.None, null);
            }

            // A property or accessor marked [Obsolete(error: true)] can't be used directly (CS0619): use its accessor methods
            // through [UnsafeAccessor] like an inaccessible one, or leave the set to reflection (G-1).
            var obsoleteError = SymbolHelpers.IsObsoleteError(property);
            var getterKind = property.GetMethod is { } getter && IsAccessible(getter, compilation) && !obsoleteError && !SymbolHelpers.IsObsoleteError(getter)
                ? AccessKind.Direct
                : canUnsafe && property.GetMethod is not null ? AccessKind.UnsafeMethod : AccessKind.None;
            var setterKind = !setter.IsInitOnly && IsAccessible(setter, compilation) && !obsoleteError && !SymbolHelpers.IsObsoleteError(setter)
                ? AccessKind.Direct
                : canUseUnsafeAccessor && CanUseUnsafeAccessorOn(setter.ContainingType, compilation) ? AccessKind.UnsafeMethod : AccessKind.None;
            if (getterKind == AccessKind.None || setterKind == AccessKind.None || !SymbolEqualityComparer.Default.Equals(setter.ContainingType, declaring))
            {
                return null;
            }

            return new SetModel(property.Name, entityName, setTypeName, SetInitKind.Setter, declaringName, null, getterKind, property.GetMethod!.MetadataName, setterKind, setter.MetadataName);
        }

        /// <summary>How many calls deep <see cref="CollectFluentReferences"/> follows helper methods that take a model builder.</summary>
        private const int MaxHelperDepth = 3;

        /// <summary>
        /// Finds <c>Entity&lt;T&gt;()</c>-style roots and the entity types a context configures by hand with an
        /// <c>IEntityTypeConfiguration&lt;T&gt;</c> (S-2). It reads the source of the context and its base contexts (a base
        /// context's <c>OnModelCreating</c> only while every override below it calls <c>base.OnModelCreating</c>), and of the
        /// helper methods (or extension methods) they call with a <c>ModelBuilder</c> or <c>EntityTypeBuilder&lt;T&gt;</c>, up
        /// to <see cref="MaxHelperDepth"/> calls deep. A configuration counts as applied by hand in any form:
        /// <c>ApplyConfiguration(x)</c> with any argument (the entity type comes from the argument's static type), or a direct
        /// <c>Configure(builder)</c> call. An <c>ApplyConfiguration</c> call the generator cannot see (a delegate, a method in
        /// another assembly) of a class it applied itself does nothing at run time (<c>ModelBuilder.ApplyConfiguration</c>,
        /// G-4); a hidden direct <c>Configure(builder)</c> call is not covered and runs the class a second time.
        /// </summary>
        private static void CollectFluentReferences(INamedTypeSymbol context, Compilation compilation, List<ITypeSymbol> roots, SortedSet<string> manuallyConfigured, CancellationToken cancellationToken)
        {
            var pending = new Queue<(SyntaxNode Node, INamedTypeSymbol? Owner, int Depth)>();
            for (var type = context; type is not null && !SymbolHelpers.IsMicroContext(type); type = type.BaseType)
            {
                foreach (var reference in type.DeclaringSyntaxReferences)
                {
                    pending.Enqueue((reference.GetSyntax(cancellationToken), type, 0));
                }

                var overrides = OnModelCreatingDeclarations(type, cancellationToken);
                if (overrides.Count > 0 && !overrides.Any(CallsBaseOnModelCreating))
                {
                    // The bases' OnModelCreating never runs for this context. Their helpers the context calls are still
                    // followed as helpers.
                    break;
                }
            }

            var visited = new HashSet<SyntaxNode>();
            while (pending.Count > 0)
            {
                var (node, owner, depth) = pending.Dequeue();
                if (!visited.Add(node) || !compilation.ContainsSyntaxTree(node.SyntaxTree))
                {
                    continue;
                }

                SemanticModel? model = null;
                foreach (var descendant in node.DescendantNodes())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    switch (descendant)
                    {
                        case GenericNameSyntax { Identifier.ValueText: "Entity" or "ComplexProperty" or "HasOne" or "HasMany", TypeArgumentList.Arguments.Count: 1 } generic:
                            model ??= compilation.GetSemanticModel(node.SyntaxTree);
                            if (model.GetTypeInfo(generic.TypeArgumentList.Arguments[0], cancellationToken).Type is { } type
                                && Substitute(type, owner) is var root
                                && !SymbolHelpers.ContainsErrorType(root))
                            {
                                roots.Add(root);
                            }

                            break;

                        case InvocationExpressionSyntax invocation:
                            var name = InvokedName(invocation);
                            var isApply = name == "ApplyConfiguration";
                            var isConfigure = name == "Configure" && invocation.ArgumentList.Arguments.Count == 1;
                            var mayBeHelper = !isApply && !isConfigure && depth < MaxHelperDepth && IsInModelBuildingMethod(invocation);
                            if (!isApply && !isConfigure && !mayBeHelper)
                            {
                                break;
                            }

                            model ??= compilation.GetSemanticModel(node.SyntaxTree);
                            var symbolInfo = model.GetSymbolInfo(invocation, cancellationToken);
                            var method = (symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault()) as IMethodSymbol;
                            if (isApply)
                            {
                                foreach (var entity in AppliedEntityTypes(invocation, method, model, cancellationToken))
                                {
                                    AddManual(manuallyConfigured, Substitute(entity, owner));
                                }
                            }
                            else if (isConfigure)
                            {
                                if (ConfiguredEntityType(method) is { } entity)
                                {
                                    AddManual(manuallyConfigured, Substitute(entity, owner));
                                }
                            }
                            else if (method is not null && TakesModelBuilder(method))
                            {
                                foreach (var reference in (method.ReducedFrom ?? method).OriginalDefinition.DeclaringSyntaxReferences)
                                {
                                    pending.Enqueue((reference.GetSyntax(cancellationToken), null, depth + 1));
                                }
                            }

                            break;
                    }
                }
            }
        }

        /// <summary>The <c>OnModelCreating(ModelBuilder)</c> overrides the type declares.</summary>
        private static List<SyntaxNode> OnModelCreatingDeclarations(INamedTypeSymbol type, CancellationToken cancellationToken)
            => type.GetMembers("OnModelCreating")
                .OfType<IMethodSymbol>()
                .Where(m => m is { IsOverride: true, Parameters.Length: 1 } && m.Parameters[0].Type.Name == "ModelBuilder")
                .SelectMany(m => m.DeclaringSyntaxReferences)
                .Select(r => r.GetSyntax(cancellationToken))
                .ToList();

        /// <summary>Whether an <c>OnModelCreating</c> override calls <c>base.OnModelCreating(...)</c> (S-2).</summary>
        private static bool CallsBaseOnModelCreating(SyntaxNode declaration)
            => declaration.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i =>
                i.Expression is MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax, Name.Identifier.ValueText: "OnModelCreating" });

        private static string? InvokedName(InvocationExpressionSyntax invocation)
            => invocation.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => null,
            };

        /// <summary>Whether the invocation is inside a method or local function with a <c>ModelBuilder</c> or <c>EntityTypeBuilder</c> parameter.</summary>
        private static bool IsInModelBuildingMethod(SyntaxNode node)
        {
            foreach (var ancestor in node.Ancestors())
            {
                var parameters = ancestor switch
                {
                    BaseMethodDeclarationSyntax method => method.ParameterList?.Parameters,
                    LocalFunctionStatementSyntax local => local.ParameterList.Parameters,
                    _ => null,
                };
                if (parameters is { } list && list.Any(p => p.Type is { } type && RightmostName(type) is "ModelBuilder" or "EntityTypeBuilder"))
                {
                    return true;
                }

                if (ancestor is TypeDeclarationSyntax)
                {
                    return false;
                }
            }

            return false;
        }

        private static string? RightmostName(TypeSyntax type)
            => type switch
            {
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => null,
            };

        /// <summary>Whether a method (a helper or an extension method) takes the model builder or an entity type builder.</summary>
        private static bool TakesModelBuilder(IMethodSymbol method)
            => (method.ReducedFrom ?? method).Parameters.Any(p => SymbolHelpers.IsCoreType(p.Type, "ModelBuilder") || SymbolHelpers.IsCoreType(p.Type, "EntityTypeBuilder"));

        /// <summary>
        /// The entity types an <c>ApplyConfiguration(...)</c> call configures: the type argument of EF Micro's
        /// <c>ModelBuilder.ApplyConfiguration&lt;T&gt;</c>, otherwise (a user-defined method of that name) every
        /// <c>IEntityTypeConfiguration&lt;T&gt;</c> of the arguments' and type arguments' static types.
        /// </summary>
        private static IEnumerable<ITypeSymbol> AppliedEntityTypes(InvocationExpressionSyntax invocation, IMethodSymbol? method, SemanticModel model, CancellationToken cancellationToken)
        {
            if (method is { TypeArguments.Length: 1 } && SymbolHelpers.IsCoreType(method.ContainingType, "ModelBuilder"))
            {
                return new[] { method.TypeArguments[0] };
            }

            var result = new List<ITypeSymbol>();
            foreach (var argument in invocation.ArgumentList.Arguments)
            {
                result.AddRange(SymbolHelpers.ConfigurationEntityTypes(model.GetTypeInfo(argument.Expression, cancellationToken).Type));
            }

            foreach (var typeArgument in method?.TypeArguments ?? ImmutableArray<ITypeSymbol>.Empty)
            {
                result.AddRange(SymbolHelpers.ConfigurationEntityTypes(typeArgument));
            }

            return result;
        }

        /// <summary>The entity type of a direct <c>IEntityTypeConfiguration&lt;T&gt;.Configure(EntityTypeBuilder&lt;T&gt;)</c> call.</summary>
        private static ITypeSymbol? ConfiguredEntityType(IMethodSymbol? method)
        {
            if (method is not { Parameters.Length: 1 }
                || method.Parameters[0].Type is not INamedTypeSymbol { TypeArguments.Length: 1 } builder
                || !SymbolHelpers.IsCoreType(builder, "EntityTypeBuilder"))
            {
                return null;
            }

            var entity = builder.TypeArguments[0];
            return SymbolHelpers.ConfigurationEntityTypes(method.ContainingType).Any(t => SymbolEqualityComparer.Default.Equals(t, entity)) ? entity : null;
        }

        private static void AddManual(SortedSet<string> manuallyConfigured, ITypeSymbol entity)
        {
            if (!SymbolHelpers.ContainsErrorType(entity))
            {
                manuallyConfigured.Add(SymbolHelpers.FullName(entity.WithNullableAnnotation(NullableAnnotation.None)));
            }
        }

        /// <summary>Replaces a type parameter of a generic base context with the type argument the context passes to it.</summary>
        private static ITypeSymbol Substitute(ITypeSymbol type, INamedTypeSymbol? owner)
        {
            if (type is not ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Type } parameter)
            {
                return type;
            }

            for (var current = owner; current is not null; current = current.ContainingType)
            {
                if (SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, current.OriginalDefinition) && parameter.Ordinal < current.TypeArguments.Length)
                {
                    return current.TypeArguments[parameter.Ordinal];
                }
            }

            return type;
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
                    if (SymbolHelpers.IsNotMapped(property))
                    {
                        continue;
                    }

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
            var complete = SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly);
            var assemblyName = type.ContainingAssembly?.Identity.Name ?? string.Empty;
            if (!SymbolHelpers.CanBeNamed(type, compilation))
            {
                // A private nested, file-local or [Obsolete(error: true)] type: no accessors, only a preservation stub that
                // names it by its runtime name (G-1).
                return new EntityModel(fullName, SymbolHelpers.TypeOfName(type), SymbolHelpers.DynamicDependencyName(type), assemblyName, type.IsValueType, false, complete,
                    EquatableArray<MemberModel>.Empty, EquatableArray<ConstructorModel>.Empty, false, EquatableArray<string>.Empty, EquatableArray<string>.Empty);
            }

            var suppressions = new SortedSet<string>(StringComparer.Ordinal);
            SymbolHelpers.CollectSuppressions(type, suppressions);
            SymbolHelpers.CollectBaseTypeSuppressions(type, suppressions); // accessors of inherited members name their declaring type
            var members = ImmutableArray.CreateBuilder<MemberModel>();
            var operators = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var property in SymbolHelpers.GetMappableProperties(type))
            {
                if (SymbolHelpers.IsNotMapped(property))
                {
                    continue; // never mapped by convention: no accessor that could reference an obsolete or experimental member
                }

                if (CreateMember(type, property, compilation, canUseUnsafeAccessor, complete) is { } member)
                {
                    members.Add(member);
                    SymbolHelpers.CollectSuppressions(property, suppressions);
                }

                CollectOperators(property.Type, compilation, operators);
            }

            var constructors = complete ? CreateConstructors(type, compilation, canUseUnsafeAccessor, suppressions) : null;
            return new EntityModel(
                fullName,
                SymbolHelpers.TypeOfName(type),
                SymbolHelpers.DynamicDependencyName(type),
                assemblyName,
                type.IsValueType,
                true,
                complete,
                members.ToEquatableArray(),
                constructors ?? EquatableArray<ConstructorModel>.Empty,
                constructors is not null,
                operators.ToEquatableArray(),
                suppressions.ToEquatableArray(),
                MayHaveTypeAttributes(type, compilation));
        }

        /// <summary>
        /// Whether the runtime could find attributes on <paramref name="type"/> (looked up with <c>inherit: true</c>, so on
        /// its base types too): <see langword="false"/> only when it and its base types (other than <c>object</c> and
        /// <c>ValueType</c>) are declared in this compilation, are not partial and declare no attributes. A type declared
        /// elsewhere counts as having them, as the assembly loaded at run time could differ from the one referenced here,
        /// and so does a partial one: another source generator, whose output is not visible here, could add them.
        /// </summary>
        private static bool MayHaveTypeAttributes(INamedTypeSymbol type, Compilation compilation)
        {
            for (var current = type; current is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) }; current = current.BaseType)
            {
                if (!SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, compilation.Assembly)
                    || !current.GetAttributes().IsEmpty
                    || current.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is TypeDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Whether the runtime could find attributes on the member <paramref name="property"/> describes: it reads them
        /// from the most derived declaration with <c>inherit: true</c> (so from the declarations it overrides too), and
        /// from the backing field of a property without a setter. <see langword="false"/> only when the property has a
        /// setter and every property of that name in the type's hierarchy is declared in this compilation without attributes
        /// (which covers overridden and hidden declarations) and is not partial (see <see cref="MayHaveTypeAttributes"/>).
        /// </summary>
        private static bool MayHaveAttributes(INamedTypeSymbol type, IPropertySymbol property, IMethodSymbol? setter, Compilation compilation)
        {
            if (setter is null)
            {
                return true;
            }

            for (var current = type; current is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) }; current = current.BaseType)
            {
                foreach (var member in current.GetMembers(property.Name))
                {
                    if (member is IPropertySymbol { IsIndexer: false } declaration
                        && (!SymbolEqualityComparer.Default.Equals(declaration.ContainingAssembly, compilation.Assembly)
                            || !declaration.GetAttributes().IsEmpty
                            || declaration.IsPartialDefinition
                            || declaration.PartialDefinitionPart is not null))
                    {
                        return true;
                    }
                }
            }

            return false;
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
                || !SymbolHelpers.CanBeNamed(type, compilation))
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
                || !SymbolHelpers.CanBeNamed(propertyType, compilation))
            {
                return null;
            }

            // [Obsolete(error: true)] members are read and written through [UnsafeAccessor]s, which do not name them.
            var obsolete = SymbolHelpers.IsObsoleteError(property);
            var declaring = property.ContainingType;
            var getter = property.GetMethod!;
            AccessKind getterKind;
            GenericAccessorModel? getterGeneric = null;
            if (IsAccessible(getter, compilation) && !obsolete && !SymbolHelpers.IsObsoleteError(getter))
            {
                getterKind = AccessKind.Direct;
            }
            else if (canUseUnsafeAccessor && CanUseUnsafeAccessor(declaring, getter.OriginalDefinition.ReturnType, compilation, out getterGeneric))
            {
                getterKind = AccessKind.UnsafeMethod;
            }
            else
            {
                return null;
            }

            var setterKind = AccessKind.None;
            string? setterName = null;
            GenericAccessorModel? setterGeneric = null;
            var setterDeclaring = declaring;
            var setter = SymbolHelpers.FindSetter(property);
            if (setter is not null)
            {
                setterDeclaring = setter.ContainingType;
                if (!setter.IsInitOnly && IsAccessible(setter, compilation) && !obsolete && !SymbolHelpers.IsObsoleteError(setter))
                {
                    setterKind = AccessKind.Direct;
                    setterName = property.Name;
                }
                else if (canUseUnsafeAccessor && CanUseUnsafeAccessor(setterDeclaring, setter.OriginalDefinition.Parameters[0].Type, compilation, out setterGeneric))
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
            else if (FindField(type, property, compilation, out var isMoreSpecific) is not { } field)
            {
                if (isMoreSpecific)
                {
                    return null;
                }

                if (!SymbolEqualityComparer.Default.Equals(declaring.ContainingAssembly, compilation.Assembly))
                {
                    // Declared on a base class from another assembly: its private setter or backing field is invisible here
                    // (only public and protected members are imported), so describing the member as not settable would be
                    // wrong. Leave it to the reflection fallback (M-4).
                    return null;
                }
            }
            else
            {
                setterDeclaring = field.ContainingType;
                if (!field.IsReadOnly && IsAccessible(field, compilation) && !SymbolHelpers.IsObsoleteError(field))
                {
                    setterKind = AccessKind.Direct;
                    setterName = field.Name;
                }
                else if (canUseUnsafeAccessor && CanUseUnsafeAccessor(setterDeclaring, field.OriginalDefinition.Type, compilation, out setterGeneric))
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
                if (element is { IsReferenceType: true } && SymbolHelpers.IsMappableCandidate(element) && SymbolHelpers.CanBeNamed(element, compilation))
                {
                    elementName = SymbolHelpers.FullName(element.WithNullableAnnotation(NullableAnnotation.None));
                }
                else
                {
                    collection = CollectionKind.None;
                }
            }

            var isGetterHidden = getterKind == AccessKind.Direct && IsHidden(type, declaring, property.Name);
            var isSetterHidden = setterKind == AccessKind.Direct && IsHidden(type, setterDeclaring, setterName!);
            if ((isGetterHidden && !SymbolHelpers.CanBeNamed(declaring, compilation)) || (isSetterHidden && !SymbolHelpers.CanBeNamed(setterDeclaring, compilation)))
            {
                return null;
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
                elementName,
                getterGeneric,
                setterGeneric,
                MayHaveAttributes(type, property, setter, compilation),
                isGetterHidden,
                isSetterHidden);
        }

        /// <summary>
        /// Whether a type more derived than <paramref name="declaring"/> declares another member with this name, such as a
        /// method, a static property or a nested type, which <c>instance.Name</c> would mean instead.
        /// </summary>
        private static bool IsHidden(INamedTypeSymbol type, INamedTypeSymbol declaring, string name)
        {
            for (var current = type; current is not null && !SymbolEqualityComparer.Default.Equals(current, declaring); current = current.BaseType)
            {
                if (!current.GetMembers(name).IsEmpty)
                {
                    return true;
                }
            }

            return false;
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

        private static EquatableArray<ConstructorModel>? CreateConstructors(INamedTypeSymbol type, Compilation compilation, bool canUseUnsafeAccessor, ISet<string> suppressions)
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
                        || !SymbolHelpers.CanBeNamed(parameter.Type, compilation))
                    {
                        return null; // a constructor the generator cannot call: let the runtime choose by reflection
                    }

                    parameters.Add(new ParameterModel(parameter.Name, SymbolHelpers.FullName(parameter.Type), SymbolHelpers.TypeOfName(parameter.Type)));
                }

                var needsUnsafe = !IsAccessible(constructor, compilation)
                                  || (hasRequiredMembers && !SymbolHelpers.HasAttribute(constructor, "System.Diagnostics.CodeAnalysis", "SetsRequiredMembersAttribute"))
                                  || SymbolHelpers.IsObsoleteError(constructor);
                if (needsUnsafe && !canUnsafe)
                {
                    return null;
                }

                SymbolHelpers.CollectSuppressions(constructor, suppressions);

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

        /// <summary>
        /// The field the runtime would use for a property without a setter (backing field, then _camel, _Name, m_camel), or
        /// <see langword="null"/>. <paramref name="isMoreSpecific"/> says that there is one, but of a more specific type
        /// (<c>List&lt;string&gt; _tags</c> for <c>IReadOnlyList&lt;string&gt; Tags</c>): only the runtime sets such fields.
        /// </summary>
        private static IFieldSymbol? FindField(INamedTypeSymbol type, IPropertySymbol property, Compilation compilation, out bool isMoreSpecific)
        {
            isMoreSpecific = false;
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
                if (FindInstanceField(type, candidate) is not { } field)
                {
                    continue;
                }

                if (SymbolEqualityComparer.Default.Equals(field.Type.WithNullableAnnotation(NullableAnnotation.None), property.Type.WithNullableAnnotation(NullableAnnotation.None)))
                {
                    return field;
                }

                if (IsAssignable(field.Type, property.Type, compilation))
                {
                    isMoreSpecific = true;
                    return null;
                }
            }

            return null;
        }

        /// <summary>The most derived instance field of this name, like <c>Type.GetField</c>: private ones only on the type itself.</summary>
        private static IFieldSymbol? FindInstanceField(INamedTypeSymbol type, string name)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                foreach (var member in current.GetMembers(name))
                {
                    if (member is IFieldSymbol { IsStatic: false } field
                        && (SymbolEqualityComparer.Default.Equals(current, type) || field.DeclaredAccessibility != Accessibility.Private))
                    {
                        return field;
                    }
                }
            }

            return null;
        }

        /// <summary>Whether a value of <paramref name="from"/> is one of <paramref name="to"/>, like <c>Type.IsAssignableFrom</c>: without conversions that make another value.</summary>
        private static bool IsAssignable(ITypeSymbol from, ITypeSymbol to, Compilation compilation)
        {
            var conversion = compilation.ClassifyCommonConversion(from, to);
            return conversion.IsImplicit
                   && !conversion.IsUserDefined
                   && !conversion.IsNumeric
                   && (!conversion.IsNullable || SymbolEqualityComparer.Default.Equals(from, SymbolHelpers.Unwrap(to)));
        }

        private static bool IsAccessible(ISymbol symbol, Compilation compilation)
            => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal
               && compilation.IsSymbolAccessibleWithin(symbol, compilation.Assembly);

        /// <summary>
        /// Whether generated code can reach a non-public member of <paramref name="declaring"/> through an
        /// <c>[UnsafeAccessor]</c>. For a constructed generic declaring type (a generic base class, M-4) the accessor must
        /// live in a generic class matching the type's definition: <paramref name="generic"/> describes it, with
        /// <paramref name="openMemberType"/> (the member's type in the definition) in the signature.
        /// </summary>
        private static bool CanUseUnsafeAccessor(INamedTypeSymbol declaring, ITypeSymbol openMemberType, Compilation compilation, out GenericAccessorModel? generic)
        {
            generic = null;
            if (CanUseUnsafeAccessorOn(declaring, compilation))
            {
                return true;
            }

            if (!IsGeneric(declaring) || declaring.IsUnboundGenericType || !SymbolHelpers.CanBeNamed(declaring, compilation))
            {
                return false;
            }

            var chain = new List<INamedTypeSymbol>();
            for (var current = declaring; current is not null; current = current.ContainingType)
            {
                chain.Insert(0, current);
            }

            var parameters = chain.SelectMany(t => t.OriginalDefinition.TypeParameters).ToList();
            var arguments = chain.SelectMany(t => t.TypeArguments).ToList();
            if (parameters.Count != arguments.Count
                || parameters.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != parameters.Count
                || arguments.Any(a => a is ITypeParameterSymbol || !SymbolHelpers.CanBeNamed(a, compilation)))
            {
                return false;
            }

            generic = new GenericAccessorModel(
                string.Join(", ", parameters.Select(p => p.Name)),
                string.Concat(parameters.Select(Constraints)),
                SymbolHelpers.FullName(declaring.OriginalDefinition),
                SymbolHelpers.FullName(openMemberType),
                string.Join(", ", arguments.Select(SymbolHelpers.FullName)));
            return true;
        }

        /// <summary>The <c>where</c> clause of a type parameter, as declared (an <c>[UnsafeAccessor]</c>'s must match).</summary>
        private static string Constraints(ITypeParameterSymbol parameter)
        {
            var parts = new List<string>();
            if (parameter.HasReferenceTypeConstraint)
            {
                parts.Add(parameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class");
            }
            else if (parameter.HasUnmanagedTypeConstraint)
            {
                parts.Add("unmanaged");
            }
            else if (parameter.HasValueTypeConstraint)
            {
                parts.Add("struct");
            }
            else if (parameter.HasNotNullConstraint)
            {
                parts.Add("notnull");
            }

            parts.AddRange(parameter.ConstraintTypes.Select(SymbolHelpers.FullName));
            if (parameter.HasConstructorConstraint && !parameter.HasValueTypeConstraint && !parameter.HasUnmanagedTypeConstraint)
            {
                parts.Add("new()");
            }

            if (parameter.AllowsRefLikeType)
            {
                parts.Add("allows ref struct");
            }

            return parts.Count == 0 ? string.Empty : " where " + parameter.Name + " : " + string.Join(", ", parts);
        }

        /// <summary>Whether generated code can name <paramref name="type"/> in an <c>[UnsafeAccessor]</c> signature.</summary>
        private static bool CanUseUnsafeAccessorOn(INamedTypeSymbol type, Compilation compilation)
        {
            if (!SymbolHelpers.CanBeNamed(type, compilation) || type.IsGenericType)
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
