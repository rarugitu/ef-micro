using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Rarugitu.EfMicro.Generator.Analyzers
{
    /// <summary>
    /// Build-time model checks (DIA-3): a conservative approximation of the runtime model validation (MAP-11), reported when
    /// the compilation ends. Entity types are those of <c>MicroSet&lt;T&gt;</c> properties, <c>modelBuilder.Entity&lt;T&gt;()</c>
    /// calls and <c>IEntityTypeConfiguration&lt;T&gt;</c> classes; anything configured with the Fluent API in a way the analyzer
    /// cannot follow is skipped rather than guessed, so a warning here means the runtime model build would fail.
    /// </summary>
    /// <remarks>
    /// Configuration on a generic builder (<c>EntityTypeBuilder&lt;T&gt;</c> in a generic base configuration, extension or helper)
    /// is followed to the type arguments the code passes for <c>T</c>; when a type parameter is never given a type argument the
    /// analyzer can see (reflection, for example), the model checks are skipped (G-6).
    /// </remarks>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class ModelAnalyzer : DiagnosticAnalyzer
    {
        private const string DataAnnotations = "System.ComponentModel.DataAnnotations";
        private const string DataAnnotationsSchema = "System.ComponentModel.DataAnnotations.Schema";

        /// <inheritdoc />
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
            Diagnostics.EntityWithoutKey,
            Diagnostics.RelationshipWithoutForeignKey,
            Diagnostics.UnsupportedConcurrencyToken,
            Diagnostics.CompositeKeyWithKeyAttributes,
            Diagnostics.ManyToManyNotSupported);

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

                var state = new State();
                start.RegisterSymbolAction(symbolContext => state.CollectType((INamedTypeSymbol)symbolContext.Symbol), SymbolKind.NamedType);
                start.RegisterOperationAction(operationContext => state.CollectInvocation((IInvocationOperation)operationContext.Operation), OperationKind.Invocation);
                start.RegisterOperationAction(operationContext => state.CollectTypeArguments(operationContext.Operation), OperationKind.ObjectCreation, OperationKind.MethodReference, OperationKind.TypeOf);
                start.RegisterCompilationEndAction(end => state.Report(end));
            });
        }

        private sealed class State
        {
            private readonly ConcurrentDictionary<ITypeSymbol, byte> _entityRoots = new(SymbolEqualityComparer.Default);
            private readonly ConcurrentDictionary<ITypeSymbol, byte> _keyConfigured = new(SymbolEqualityComparer.Default);
            private readonly ConcurrentDictionary<ITypeSymbol, byte> _foreignKeyConfigured = new(SymbolEqualityComparer.Default);
            private readonly ConcurrentDictionary<ITypeSymbol, byte> _ignoredTypes = new(SymbolEqualityComparer.Default);
            private readonly ConcurrentDictionary<ITypeSymbol, byte> _nonEntityTypes = new(SymbolEqualityComparer.Default);
            private readonly ConcurrentDictionary<(ITypeSymbol Type, string Member), byte> _ignoredMembers = new(new TypeMemberComparer());
            private readonly ConcurrentBag<(IInvocationOperation Invocation, ITypeSymbol PropertyType, (ITypeSymbol Type, string Member)? Property)> _concurrencyTokens = new();

            // Properties made store-generated with IsRowVersion() or ValueGeneratedOnAddOrUpdate(), and the property types of
            // builders the analyzer could not tie to a property (G-6).
            private readonly ConcurrentDictionary<(ITypeSymbol Type, string Member), byte> _generatedMembers = new(new TypeMemberComparer());
            private readonly ConcurrentDictionary<ITypeSymbol, byte> _unfollowedGeneratedTypes = new(SymbolEqualityComparer.Default);

            // Fluent relationships: navigation -> the inverse navigation it was paired with (null: none), and the types of
            // relationships the analyzer could not follow (G-6).
            private readonly ConcurrentDictionary<(ITypeSymbol Type, string Member), string?> _configuredInverses = new(new TypeMemberComparer());
            private readonly ConcurrentDictionary<ITypeSymbol, byte> _unfollowedRelationshipTypes = new(SymbolEqualityComparer.Default);

            // Type parameters of generic builders' code in this assembly -> the type arguments passed for them (G-6).
            private readonly ConcurrentDictionary<ITypeParameterSymbol, ConcurrentDictionary<ITypeSymbol, byte>> _bindings = new(SymbolEqualityComparer.Default);

            // The configuration above with type parameters replaced by the types bound to them (Report).
            private HashSet<ITypeSymbol> _keyed = new(SymbolEqualityComparer.Default);
            private HashSet<ITypeSymbol> _foreignKeyed = new(SymbolEqualityComparer.Default);
            private HashSet<ITypeSymbol> _ignored = new(SymbolEqualityComparer.Default);
            private HashSet<ITypeSymbol> _nonEntities = new(SymbolEqualityComparer.Default);
            private HashSet<(ITypeSymbol Type, string Member)> _ignoredProperties = new(new TypeMemberComparer());
            private HashSet<(ITypeSymbol Type, string Member)> _generated = new(new TypeMemberComparer());
            private HashSet<string> _generatedInAnyType = new(StringComparer.Ordinal);
            private HashSet<ITypeSymbol> _unfollowedGenerated = new(SymbolEqualityComparer.Default);
            private Dictionary<(ITypeSymbol Type, string Member), string?> _inverses = new(new TypeMemberComparer());
            private HashSet<ITypeSymbol> _unfollowedRelationships = new(SymbolEqualityComparer.Default);

            public void CollectType(INamedTypeSymbol type)
            {
                if (type.TypeKind == TypeKind.Class && !type.IsAbstract && SymbolHelpers.DerivesFromMicroContext(type))
                {
                    for (var current = type; current is not null && !SymbolHelpers.IsMicroContext(current); current = current.BaseType)
                    {
                        foreach (var member in current.GetMembers())
                        {
                            if (member is IPropertySymbol { IsStatic: false } property && SymbolHelpers.MicroSetEntityType(property.Type) is { } entity)
                            {
                                AddRoot(entity);
                            }
                        }
                    }
                }

                foreach (var @interface in type.AllInterfaces)
                {
                    if (SymbolHelpers.ConfigurationEntityType(@interface) is { } configured && !type.IsAbstract)
                    {
                        AddRoot(configured);
                    }

                    Bind(@interface);
                }

                for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
                {
                    Bind(baseType);
                }
            }

            public void CollectTypeArguments(IOperation operation)
            {
                switch (operation)
                {
                    case IObjectCreationOperation creation:
                        Bind(creation.Type);
                        break;
                    case IMethodReferenceOperation reference:
                        Bind(reference.Method);
                        break;
                    case ITypeOfOperation typeOf:
                        Bind(typeOf.TypeOperand);
                        break;
                }
            }

            public void CollectInvocation(IInvocationOperation invocation)
            {
                var method = invocation.TargetMethod;
                Bind(method);
                var containing = method.ContainingType;
                if (containing?.ContainingNamespace?.ToDisplayString() != SymbolHelpers.CoreNamespace)
                {
                    return;
                }

                var builderEntity = containing.IsGenericType && containing.Name == "EntityTypeBuilder" ? containing.TypeArguments[0] : null;
                switch (method.Name)
                {
                    case "Entity" when containing.Name == "ModelBuilder" && method.TypeArguments.Length == 1:
                        AddRoot(method.TypeArguments[0]);
                        break;

                    case "Ignore" when containing.Name == "ModelBuilder" && method.TypeArguments.Length == 1:
                        _ignoredTypes.TryAdd(Normalize(method.TypeArguments[0]), 0);
                        break;

                    case "Ignore" when builderEntity is not null:
                        if (MemberName(invocation) is { } ignored)
                        {
                            _ignoredMembers.TryAdd((Normalize(builderEntity), ignored), 0);
                        }

                        break;

                    case "HasKey" or "HasNoKey" when builderEntity is not null:
                        _keyConfigured.TryAdd(Normalize(builderEntity), 0);
                        break;

                    case "HasForeignKey" or "HasPrincipalKey":
                        foreach (var argument in containing.TypeArguments.Concat(method.TypeArguments))
                        {
                            _foreignKeyConfigured.TryAdd(Normalize(argument), 0);
                        }

                        break;

                    case "ComplexProperty" or "ComplexProperties" or "HasConversion" or "HaveConversion" or "Properties":
                        foreach (var argument in method.TypeArguments.Concat(containing.TypeArguments))
                        {
                            if (!SymbolEqualityComparer.Default.Equals(argument, builderEntity))
                            {
                                _nonEntityTypes.TryAdd(Normalize(argument), 0);
                            }
                        }

                        if (method.Name == "HasConversion" && containing.Name == "PropertyBuilder" && containing.TypeArguments.Length == 1)
                        {
                            _nonEntityTypes.TryAdd(Normalize(containing.TypeArguments[0]), 0);
                        }

                        break;

                    case "IsConcurrencyToken" when containing.Name == "PropertyBuilder" && containing.TypeArguments.Length == 1:
                        if (!(invocation.Arguments.Length == 1 && invocation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: false }))
                        {
                            _concurrencyTokens.Add((invocation, containing.TypeArguments[0], ConfiguredProperty(invocation)));
                        }

                        break;

                    case "IsRowVersion" or "ValueGeneratedOnAddOrUpdate" when containing.Name == "PropertyBuilder" && containing.TypeArguments.Length == 1:
                        if (ConfiguredProperty(invocation) is { } generated)
                        {
                            _generatedMembers.TryAdd(generated, 0);
                        }
                        else
                        {
                            _unfollowedGeneratedTypes.TryAdd(Normalize(containing.TypeArguments[0]), 0);
                        }

                        break;

                    case "WithOne" or "WithMany" when containing.Name is "CollectionNavigationBuilder" or "ReferenceNavigationBuilder" && containing.TypeArguments.Length == 2:
                        CollectRelationship(invocation, Normalize(containing.TypeArguments[0]), Normalize(containing.TypeArguments[1]));
                        break;
                }
            }

            /// <summary>Records a <c>HasOne/HasMany(...).WithOne/WithMany(...)</c> pair, or the types when the pair cannot be followed.</summary>
            private void CollectRelationship(IInvocationOperation with, ITypeSymbol entity, ITypeSymbol related)
            {
                if (FollowLocal(with.Instance) is IInvocationOperation { TargetMethod.Name: "HasOne" or "HasMany" } has
                    && TryNavigationName(has, out var navigation)
                    && TryNavigationName(with, out var inverse))
                {
                    if (navigation is not null)
                    {
                        _configuredInverses[(entity, navigation)] = inverse;
                    }

                    if (inverse is not null)
                    {
                        _configuredInverses[(related, inverse)] = navigation;
                    }

                    return;
                }

                _unfollowedRelationshipTypes.TryAdd(entity, 0);
                _unfollowedRelationshipTypes.TryAdd(related, 0);
            }

            /// <summary>The navigation named by the optional first argument: <see langword="null"/> when there is none.</summary>
            private static bool TryNavigationName(IInvocationOperation invocation, out string? name)
            {
                name = null;
                if (invocation.Arguments.Length == 0)
                {
                    return true;
                }

                var value = SkipConversions(invocation.Arguments[0].Value);
                if (value?.ConstantValue is { HasValue: true, Value: null })
                {
                    return true;
                }

                name = MemberName(invocation);
                return name is not null;
            }

            /// <summary>
            /// The (entity type, property) a <c>PropertyBuilder</c> call configures, following the fluent chain back to
            /// <c>Property(...)</c>, through a local variable initialised with it; <see langword="null"/> when it cannot be followed.
            /// </summary>
            private static (ITypeSymbol Type, string Member)? ConfiguredProperty(IInvocationOperation invocation)
            {
                var current = FollowLocal(invocation.Instance);
                for (var depth = 0; depth < 32 && current is IInvocationOperation inner; depth++)
                {
                    var builder = inner.TargetMethod.ContainingType;
                    if (inner.TargetMethod.Name == "Property" && builder is { IsGenericType: true, Name: "EntityTypeBuilder" or "ComplexPropertyBuilder" })
                    {
                        return MemberName(inner) is { } name ? (Normalize(builder.TypeArguments[0]), name) : null;
                    }

                    if (builder is not { Name: "PropertyBuilder" })
                    {
                        return null;
                    }

                    current = FollowLocal(inner.Instance);
                }

                return null;
            }

            /// <summary>The operation without conversions; for a local variable, its initializer (G-6).</summary>
            private static IOperation? FollowLocal(IOperation? operation)
            {
                operation = SkipConversions(operation);
                if (operation is ILocalReferenceOperation { Local.DeclaringSyntaxReferences: { Length: 1 } references }
                    && references[0].GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } value }
                    && operation.SemanticModel is { } model
                    && model.SyntaxTree == value.SyntaxTree)
                {
                    return SkipConversions(model.GetOperation(value));
                }

                return operation;
            }

            private static IOperation? SkipConversions(IOperation? operation)
            {
                while (operation is IConversionOperation conversion)
                {
                    operation = conversion.Operand;
                }

                return operation;
            }

            /// <summary>Records the type arguments a constructed generic type passes for type parameters declared in source.</summary>
            private void Bind(ITypeSymbol? type, int depth = 0)
            {
                if (depth > 8)
                {
                    return;
                }

                if (type is IArrayTypeSymbol array)
                {
                    Bind(array.ElementType, depth + 1);
                    return;
                }

                for (var current = type as INamedTypeSymbol; current is not null; current = current.ContainingType)
                {
                    if (current.IsGenericType && !SymbolEqualityComparer.Default.Equals(current, current.OriginalDefinition))
                    {
                        var parameters = current.OriginalDefinition.TypeParameters;
                        for (var i = 0; i < parameters.Length && i < current.TypeArguments.Length; i++)
                        {
                            AddBinding(parameters[i], current.TypeArguments[i]);
                            Bind(current.TypeArguments[i], depth + 1);
                        }
                    }
                }
            }

            private void Bind(IMethodSymbol method)
            {
                if (method.ReducedFrom is not null && method.GetConstructedReducedFrom() is { } unreduced)
                {
                    method = unreduced;
                }

                if (method.IsGenericMethod)
                {
                    var parameters = method.OriginalDefinition.TypeParameters;
                    for (var i = 0; i < parameters.Length && i < method.TypeArguments.Length; i++)
                    {
                        AddBinding(parameters[i], method.TypeArguments[i]);
                        Bind(method.TypeArguments[i], 1);
                    }
                }

                Bind(method.ContainingType);
            }

            private void AddBinding(ITypeParameterSymbol parameter, ITypeSymbol argument)
            {
                if (!SymbolEqualityComparer.Default.Equals(parameter, argument) && parameter.Locations.Any(l => l.IsInSource))
                {
                    _bindings.GetOrAdd(parameter, _ => new ConcurrentDictionary<ITypeSymbol, byte>(SymbolEqualityComparer.Default)).TryAdd(Normalize(argument), 0);
                }
            }

            /// <summary>
            /// The types a configured type stands for: itself, or for a type parameter the types bound to it (transitively).
            /// Sets <paramref name="unresolved"/> when a type parameter has no binding the analyzer can see.
            /// </summary>
            private List<ITypeSymbol> Resolve(ITypeSymbol type, ref bool unresolved)
            {
                var result = new List<ITypeSymbol>();
                var pending = new Stack<ITypeSymbol>();
                var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
                pending.Push(type);
                while (pending.Count > 0)
                {
                    var current = pending.Pop();
                    if (!seen.Add(current))
                    {
                        continue;
                    }

                    if (current is not ITypeParameterSymbol parameter)
                    {
                        result.Add(current);
                    }
                    else if (_bindings.TryGetValue(parameter.OriginalDefinition as ITypeParameterSymbol ?? parameter, out var bound) && !bound.IsEmpty)
                    {
                        foreach (var argument in bound.Keys)
                        {
                            pending.Push(argument);
                        }
                    }
                    else
                    {
                        unresolved = true;
                    }
                }

                return result;
            }

            private HashSet<ITypeSymbol> ResolveAll(IEnumerable<ITypeSymbol> types, ref bool unresolved)
            {
                var result = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
                foreach (var type in types)
                {
                    result.UnionWith(Resolve(type, ref unresolved));
                }

                return result;
            }

            private HashSet<(ITypeSymbol Type, string Member)> ResolveAll(IEnumerable<(ITypeSymbol Type, string Member)> members, ref bool unresolved)
            {
                var result = new HashSet<(ITypeSymbol Type, string Member)>(new TypeMemberComparer());
                foreach (var (type, member) in members)
                {
                    foreach (var resolved in Resolve(type, ref unresolved))
                    {
                        result.Add((resolved, member));
                    }
                }

                return result;
            }

            public void Report(CompilationAnalysisContext context)
            {
                // Model checks need every key and ignore the Fluent API configures, and relationship checks every foreign key and
                // relationship: when one of them is on a type parameter no type argument is seen for, skip them rather than
                // guess (G-6).
                var unresolved = false;
                _keyed = ResolveAll(_keyConfigured.Keys, ref unresolved);
                _ignored = ResolveAll(_ignoredTypes.Keys, ref unresolved);
                _ignoredProperties = ResolveAll(_ignoredMembers.Keys, ref unresolved);
                var relationshipsUnresolved = false;
                _foreignKeyed = ResolveAll(_foreignKeyConfigured.Keys, ref relationshipsUnresolved);
                _nonEntities = ResolveAll(_nonEntityTypes.Keys, ref relationshipsUnresolved);
                _unfollowedRelationships = ResolveAll(_unfollowedRelationshipTypes.Keys, ref relationshipsUnresolved);
                _inverses = new Dictionary<(ITypeSymbol Type, string Member), string?>(new TypeMemberComparer());
                foreach (var pair in _configuredInverses)
                {
                    foreach (var type in Resolve(pair.Key.Type, ref relationshipsUnresolved))
                    {
                        _inverses[(type, pair.Key.Member)] = pair.Value;
                    }
                }

                var generatedUnresolved = false;
                _unfollowedGenerated = ResolveAll(_unfollowedGeneratedTypes.Keys, ref generatedUnresolved);
                _generated = new HashSet<(ITypeSymbol Type, string Member)>(new TypeMemberComparer());
                _generatedInAnyType = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (type, member) in _generatedMembers.Keys)
                {
                    var memberUnresolved = false;
                    foreach (var resolved in Resolve(type, ref memberUnresolved))
                    {
                        _generated.Add((resolved, member));
                    }

                    if (memberUnresolved)
                    {
                        _generatedInAnyType.Add(member);
                    }
                }

                if (!unresolved)
                {
                    var entities = _entityRoots.Keys
                        .Where(t => !_ignored.Contains(t))
                        .OfType<INamedTypeSymbol>()
                        .ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

                    foreach (var entity in entities.OrderBy(e => e.ToDisplayString(), StringComparer.Ordinal))
                    {
                        context.CancellationToken.ThrowIfCancellationRequested();
                        CheckKey(context, entity);
                        CheckProperties(context, entity, entities, checkRelationships: !relationshipsUnresolved, checkConcurrency: !generatedUnresolved);
                    }
                }

                foreach (var (invocation, propertyType, property) in _concurrencyTokens)
                {
                    if (property is not { } target
                        || target.Type is ITypeParameterSymbol
                        || IsVersionCounterType(propertyType)
                        || ChainConfiguresRowVersion(invocation)
                        || IsStoreGenerated(target.Type, target.Member))
                    {
                        continue; // a supported token, or a builder the analyzer cannot tie to one property (G-6)
                    }

                    var location = invocation.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } ? access.Name.GetLocation() : invocation.Syntax.GetLocation();
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.UnsupportedConcurrencyToken, location, $"{target.Type.Name}.{target.Member}", propertyType.ToDisplayString()));
                }
            }

            /// <summary>Whether the property is made store-generated by an attribute or by Fluent configuration elsewhere.</summary>
            private bool IsStoreGenerated(ITypeSymbol type, string member)
            {
                if (_generated.Contains((type, member)) || _generatedInAnyType.Contains(member))
                {
                    return true;
                }

                if (type is INamedTypeSymbol named
                    && SymbolHelpers.GetMappableProperties(named).FirstOrDefault(p => p.Name == member) is { } property)
                {
                    return SymbolHelpers.HasInheritedAttribute(property, DataAnnotations, "TimestampAttribute") || IsComputed(property) || _unfollowedGenerated.Contains(Normalize(property.Type));
                }

                return false;
            }

            private void CheckKey(CompilationAnalysisContext context, INamedTypeSymbol entity)
            {
                if (_keyed.Contains(entity)
                    || SymbolHelpers.HasInheritedAttribute(entity, SymbolHelpers.CoreNamespace, "KeylessAttribute")
                    || SymbolHelpers.HasInheritedAttribute(entity, SymbolHelpers.CoreNamespace, "PrimaryKeyAttribute"))
                {
                    return;
                }

                var properties = MappedProperties(entity).ToList();
                var keyed = properties.Where(p => SymbolHelpers.HasInheritedAttribute(p, DataAnnotations, "KeyAttribute")).ToList();
                if (keyed.Count > 1)
                {
                    Report(context, Diagnostics.CompositeKeyWithKeyAttributes, entity, null, entity.Name, string.Join(", ", keyed.Select(p => p.Name)));
                    return;
                }

                if (keyed.Count == 1 || FindConventionKey(entity, properties) is not null)
                {
                    return;
                }

                Report(context, Diagnostics.EntityWithoutKey, entity, null, entity.Name, entity.Name);
            }

            private void CheckProperties(CompilationAnalysisContext context, INamedTypeSymbol entity, ImmutableHashSet<INamedTypeSymbol> entities, bool checkRelationships, bool checkConcurrency)
            {
                foreach (var property in MappedProperties(entity))
                {
                    if (checkConcurrency
                        && SymbolHelpers.HasInheritedAttribute(property, DataAnnotations, "ConcurrencyCheckAttribute")
                        && !IsVersionCounterType(property.Type)
                        && !IsStoreGenerated(entity, property.Name))
                    {
                        Report(context, Diagnostics.UnsupportedConcurrencyToken, property, null, $"{entity.Name}.{property.Name}", property.Type.ToDisplayString());
                    }

                    if (!checkRelationships || _foreignKeyed.Contains(entity) || _unfollowedRelationships.Contains(entity))
                    {
                        continue;
                    }

                    var kind = SymbolHelpers.GetCollectionKind(property.Type, out var element);
                    if (kind != CollectionKind.None)
                    {
                        if (element is INamedTypeSymbol && Normalize(element) is INamedTypeSymbol dependent && entities.Contains(dependent) && !_nonEntities.Contains(dependent) && !_foreignKeyed.Contains(dependent) && !_unfollowedRelationships.Contains(dependent))
                        {
                            CheckCollection(context, entity, property, dependent);
                        }
                    }
                    else if (Normalize(SymbolHelpers.Unwrap(property.Type)) is INamedTypeSymbol principal
                             && entities.Contains(principal)
                             && !_nonEntities.Contains(principal)
                             && !_foreignKeyed.Contains(principal)
                             && !_unfollowedRelationships.Contains(principal))
                    {
                        CheckReference(context, entity, property, principal);
                    }
                }
            }

            private void CheckReference(CompilationAnalysisContext context, INamedTypeSymbol dependent, IPropertySymbol navigation, INamedTypeSymbol principal)
            {
                // One-to-one (a reference navigation back): the dependent side is decided by the FK, so skip.
                var inverse = FindInverse(principal, dependent, navigation);
                if (inverse is not null && SymbolHelpers.GetCollectionKind(inverse.Type, out _) == CollectionKind.None)
                {
                    return;
                }

                if (HasExplicitForeignKey(dependent, navigation, inverse) || PrincipalKeyName(principal) is not { } key)
                {
                    return;
                }

                var candidates = ForeignKeyCandidates(navigation.Name, principal, key);
                if (!HasAnyProperty(dependent, candidates))
                {
                    Report(context, Diagnostics.RelationshipWithoutForeignKey, navigation, null, dependent.Name, principal.Name, $"{dependent.Name}.{navigation.Name}", navigation.Name + key);
                }
            }

            private void CheckCollection(CompilationAnalysisContext context, INamedTypeSymbol principal, IPropertySymbol navigation, INamedTypeSymbol dependent)
            {
                var inverse = FindInverse(dependent, principal, navigation);
                if (inverse is not null)
                {
                    if (SymbolHelpers.GetCollectionKind(inverse.Type, out _) != CollectionKind.None)
                    {
                        if (string.CompareOrdinal(principal.ToDisplayString(), dependent.ToDisplayString()) <= 0)
                        {
                            Report(context, Diagnostics.ManyToManyNotSupported, navigation, null, principal.Name, navigation.Name, dependent.Name, inverse.Name);
                        }
                    }

                    return; // the reference navigation on the dependent is checked on its own
                }

                if (SymbolHelpers.HasInheritedAttribute(navigation, DataAnnotationsSchema, "ForeignKeyAttribute") || PrincipalKeyName(principal) is not { } key)
                {
                    return;
                }

                if (!HasAnyProperty(dependent, ForeignKeyCandidates(null, principal, key)))
                {
                    Report(context, Diagnostics.RelationshipWithoutForeignKey, navigation, null, dependent.Name, principal.Name, $"{principal.Name}.{navigation.Name}", principal.Name + key);
                }
            }

            private IPropertySymbol? FindInverse(INamedTypeSymbol target, INamedTypeSymbol source, IPropertySymbol navigation)
            {
                // Paired with HasOne/HasMany(...).WithOne/WithMany(...): that inverse, or none (G-6).
                if (_inverses.TryGetValue((source, navigation.Name), out var configured))
                {
                    return configured is null ? null : MappedProperties(target).FirstOrDefault(p => p.Name == configured);
                }

                var named = SymbolHelpers.GetInheritedAttribute(navigation, DataAnnotationsSchema, "InversePropertyAttribute")?.ConstructorArguments.FirstOrDefault().Value as string;
                foreach (var candidate in MappedProperties(target))
                {
                    if ((named is not null && candidate.Name != named)
                        || (_inverses.TryGetValue((target, candidate.Name), out var paired) && paired != navigation.Name))
                    {
                        continue;
                    }

                    var candidateTarget = SymbolHelpers.GetCollectionKind(candidate.Type, out var element) != CollectionKind.None ? element : SymbolHelpers.Unwrap(candidate.Type);
                    if (candidateTarget is not null
                        && SymbolEqualityComparer.Default.Equals(Normalize(candidateTarget), source)
                        && !(SymbolEqualityComparer.Default.Equals(target, source) && candidate.Name == navigation.Name))
                    {
                        return candidate;
                    }
                }

                return null;
            }

            private bool HasExplicitForeignKey(INamedTypeSymbol dependent, IPropertySymbol navigation, IPropertySymbol? inverse)
                => SymbolHelpers.HasInheritedAttribute(navigation, DataAnnotationsSchema, "ForeignKeyAttribute")
                   || (inverse is not null && SymbolHelpers.HasInheritedAttribute(inverse, DataAnnotationsSchema, "ForeignKeyAttribute"))
                   || MappedProperties(dependent).Any(p => SymbolHelpers.GetInheritedAttribute(p, DataAnnotationsSchema, "ForeignKeyAttribute")?.ConstructorArguments.FirstOrDefault().Value as string == navigation.Name);

            /// <summary>The runtime's FK conventions: &lt;navigation&gt;&lt;key&gt;, &lt;navigation&gt;Id, &lt;principal&gt;&lt;key&gt;, &lt;principal&gt;Id, or the key name itself.</summary>
            private static List<string> ForeignKeyCandidates(string? navigationName, INamedTypeSymbol principal, string key)
            {
                var candidates = new List<string>();
                if (navigationName is not null)
                {
                    candidates.Add(navigationName + key);
                    candidates.Add(navigationName + "Id");
                }

                candidates.Add(principal.Name + key);
                candidates.Add(principal.Name + "Id");
                if (key.StartsWith(principal.Name, StringComparison.OrdinalIgnoreCase))
                {
                    candidates.Add(key);
                }

                return candidates;
            }

            private bool HasAnyProperty(INamedTypeSymbol type, List<string> names)
                => MappedProperties(type).Any(p => names.Any(n => string.Equals(n, p.Name, StringComparison.OrdinalIgnoreCase)));

            /// <summary>The single-property primary key name, or <see langword="null"/> when composite, configured or unknown.</summary>
            private string? PrincipalKeyName(INamedTypeSymbol principal)
            {
                if (_keyed.Contains(principal) || SymbolHelpers.HasInheritedAttribute(principal, SymbolHelpers.CoreNamespace, "PrimaryKeyAttribute"))
                {
                    return null;
                }

                var properties = MappedProperties(principal).ToList();
                var keyed = properties.Where(p => SymbolHelpers.HasInheritedAttribute(p, DataAnnotations, "KeyAttribute")).ToList();
                return keyed.Count switch
                {
                    1 => keyed[0].Name,
                    0 => FindConventionKey(principal, properties)?.Name,
                    _ => null,
                };
            }

            private static IPropertySymbol? FindConventionKey(INamedTypeSymbol entity, List<IPropertySymbol> properties)
                => properties.FirstOrDefault(p => string.Equals(p.Name, "Id", StringComparison.OrdinalIgnoreCase))
                   ?? properties.FirstOrDefault(p => string.Equals(p.Name, entity.Name + "Id", StringComparison.OrdinalIgnoreCase));

            private IEnumerable<IPropertySymbol> MappedProperties(INamedTypeSymbol type)
            {
                foreach (var property in SymbolHelpers.GetMappableProperties(type))
                {
                    if (!SymbolHelpers.HasInheritedAttribute(property, DataAnnotationsSchema, "NotMappedAttribute")
                        && !_ignoredProperties.Contains((type, property.Name))
                        && !_ignored.Contains(Normalize(SymbolHelpers.Unwrap(property.Type))))
                    {
                        yield return property;
                    }
                }
            }

            private static bool IsComputed(IPropertySymbol property)
                => SymbolHelpers.GetInheritedAttribute(property, DataAnnotationsSchema, "DatabaseGeneratedAttribute") is { ConstructorArguments.Length: 1 } generated
                   && generated.ConstructorArguments[0].Value is 2; // DatabaseGeneratedOption.Computed

            private static bool IsVersionCounterType(ITypeSymbol type)
                => SymbolHelpers.Unwrap(type).SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64;

            /// <summary>Whether the fluent chain around IsConcurrencyToken() also calls IsRowVersion() or ValueGeneratedOnAddOrUpdate().</summary>
            private static bool ChainConfiguresRowVersion(IInvocationOperation invocation)
            {
                for (IOperation? current = invocation.Instance; current is IInvocationOperation inner; current = inner.Instance)
                {
                    if (inner.TargetMethod.Name is "IsRowVersion" or "ValueGeneratedOnAddOrUpdate")
                    {
                        return true;
                    }
                }

                for (var parent = invocation.Parent; parent is IInvocationOperation outer; parent = outer.Parent)
                {
                    if (outer.TargetMethod.Name is "IsRowVersion" or "ValueGeneratedOnAddOrUpdate")
                    {
                        return true;
                    }
                }

                return false;
            }

            /// <summary>The member named by <c>e =&gt; e.Member</c> or <c>"Member"</c> in the first argument.</summary>
            private static string? MemberName(IInvocationOperation invocation)
            {
                if (invocation.Arguments.Length == 0)
                {
                    return null;
                }

                var value = invocation.Arguments[0].Value;
                if (value.ConstantValue is { HasValue: true, Value: string text })
                {
                    return text;
                }

                return value.Syntax is LambdaExpressionSyntax { Body: MemberAccessExpressionSyntax access } ? access.Name.Identifier.ValueText : null;
            }

            private void AddRoot(ITypeSymbol type)
            {
                if (!SymbolHelpers.ContainsErrorType(type) && type is INamedTypeSymbol { TypeKind: TypeKind.Class })
                {
                    _entityRoots.TryAdd(Normalize(type), 0);
                }
            }

            private static ITypeSymbol Normalize(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.None);

            private static void Report(CompilationAnalysisContext context, DiagnosticDescriptor descriptor, ISymbol symbol, Location? location, params object[] arguments)
            {
                location ??= symbol.Locations.FirstOrDefault(l => l.IsInSource);
                if (location is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(descriptor, location, arguments));
                }
            }
        }

        private sealed class TypeMemberComparer : IEqualityComparer<(ITypeSymbol Type, string Member)>
        {
            public bool Equals((ITypeSymbol Type, string Member) x, (ITypeSymbol Type, string Member) y)
                => SymbolEqualityComparer.Default.Equals(x.Type, y.Type) && x.Member == y.Member;

            public int GetHashCode((ITypeSymbol Type, string Member) obj)
                => unchecked((SymbolEqualityComparer.Default.GetHashCode(obj.Type) * 397) ^ obj.Member.GetHashCode());
        }
    }
}
