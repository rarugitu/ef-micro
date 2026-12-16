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
            private readonly ConcurrentBag<(IInvocationOperation Invocation, ITypeSymbol PropertyType)> _concurrencyTokens = new();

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
                }
            }

            public void CollectInvocation(IInvocationOperation invocation)
            {
                var method = invocation.TargetMethod;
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
                            _concurrencyTokens.Add((invocation, containing.TypeArguments[0]));
                        }

                        break;
                }
            }

            public void Report(CompilationAnalysisContext context)
            {
                var entities = _entityRoots.Keys
                    .Where(t => !_ignoredTypes.ContainsKey(t))
                    .OfType<INamedTypeSymbol>()
                    .ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

                foreach (var entity in entities.OrderBy(e => e.ToDisplayString(), StringComparer.Ordinal))
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    CheckKey(context, entity);
                    CheckProperties(context, entity, entities);
                }

                foreach (var (invocation, propertyType) in _concurrencyTokens)
                {
                    if (!IsVersionCounterType(propertyType) && !ChainConfiguresRowVersion(invocation))
                    {
                        var location = invocation.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } ? access.Name.GetLocation() : invocation.Syntax.GetLocation();
                        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.UnsupportedConcurrencyToken, location, DescribeFluentProperty(invocation), propertyType.ToDisplayString()));
                    }
                }
            }

            private void CheckKey(CompilationAnalysisContext context, INamedTypeSymbol entity)
            {
                if (_keyConfigured.ContainsKey(entity)
                    || SymbolHelpers.HasAttribute(entity, SymbolHelpers.CoreNamespace, "KeylessAttribute")
                    || SymbolHelpers.HasAttribute(entity, SymbolHelpers.CoreNamespace, "PrimaryKeyAttribute"))
                {
                    return;
                }

                var properties = MappedProperties(entity).ToList();
                var keyed = properties.Where(p => SymbolHelpers.HasAttribute(p, DataAnnotations, "KeyAttribute")).ToList();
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

            private void CheckProperties(CompilationAnalysisContext context, INamedTypeSymbol entity, ImmutableHashSet<INamedTypeSymbol> entities)
            {
                foreach (var property in MappedProperties(entity))
                {
                    if (SymbolHelpers.HasAttribute(property, DataAnnotations, "ConcurrencyCheckAttribute")
                        && !SymbolHelpers.HasAttribute(property, DataAnnotations, "TimestampAttribute")
                        && !IsComputed(property)
                        && !IsVersionCounterType(property.Type))
                    {
                        Report(context, Diagnostics.UnsupportedConcurrencyToken, property, null, $"{entity.Name}.{property.Name}", property.Type.ToDisplayString());
                    }

                    if (_foreignKeyConfigured.ContainsKey(entity))
                    {
                        continue;
                    }

                    var kind = SymbolHelpers.GetCollectionKind(property.Type, out var element);
                    if (kind != CollectionKind.None)
                    {
                        if (element is INamedTypeSymbol && Normalize(element) is INamedTypeSymbol dependent && entities.Contains(dependent) && !_nonEntityTypes.ContainsKey(dependent) && !_foreignKeyConfigured.ContainsKey(dependent))
                        {
                            CheckCollection(context, entity, property, dependent);
                        }
                    }
                    else if (Normalize(SymbolHelpers.Unwrap(property.Type)) is INamedTypeSymbol principal
                             && entities.Contains(principal)
                             && !_nonEntityTypes.ContainsKey(principal)
                             && !_foreignKeyConfigured.ContainsKey(principal))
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

                if (SymbolHelpers.HasAttribute(navigation, DataAnnotationsSchema, "ForeignKeyAttribute") || PrincipalKeyName(principal) is not { } key)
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
                var named = SymbolHelpers.GetAttribute(navigation, DataAnnotationsSchema, "InversePropertyAttribute")?.ConstructorArguments.FirstOrDefault().Value as string;
                foreach (var candidate in MappedProperties(target))
                {
                    if (named is not null && candidate.Name != named)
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
                => SymbolHelpers.HasAttribute(navigation, DataAnnotationsSchema, "ForeignKeyAttribute")
                   || (inverse is not null && SymbolHelpers.HasAttribute(inverse, DataAnnotationsSchema, "ForeignKeyAttribute"))
                   || MappedProperties(dependent).Any(p => SymbolHelpers.GetAttribute(p, DataAnnotationsSchema, "ForeignKeyAttribute")?.ConstructorArguments.FirstOrDefault().Value as string == navigation.Name);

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
                if (_keyConfigured.ContainsKey(principal) || SymbolHelpers.HasAttribute(principal, SymbolHelpers.CoreNamespace, "PrimaryKeyAttribute"))
                {
                    return null;
                }

                var properties = MappedProperties(principal).ToList();
                var keyed = properties.Where(p => SymbolHelpers.HasAttribute(p, DataAnnotations, "KeyAttribute")).ToList();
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
                    if (!SymbolHelpers.HasAttribute(property, DataAnnotationsSchema, "NotMappedAttribute")
                        && !_ignoredMembers.ContainsKey((type, property.Name))
                        && !_ignoredTypes.ContainsKey(Normalize(SymbolHelpers.Unwrap(property.Type))))
                    {
                        yield return property;
                    }
                }
            }

            private static bool IsComputed(IPropertySymbol property)
                => SymbolHelpers.GetAttribute(property, DataAnnotationsSchema, "DatabaseGeneratedAttribute") is { ConstructorArguments.Length: 1 } generated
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

            private static string DescribeFluentProperty(IInvocationOperation invocation)
            {
                for (IOperation? current = invocation.Instance; current is IInvocationOperation inner; current = inner.Instance)
                {
                    if (inner.TargetMethod.Name == "Property"
                        && inner.TargetMethod.ContainingType is { IsGenericType: true } builder
                        && MemberName(inner) is { } name)
                    {
                        return $"{builder.TypeArguments[0].Name}.{name}";
                    }
                }

                return "the property";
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
