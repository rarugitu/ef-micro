using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using Rarugitu.EfMicro.Metadata.Conventions;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Metadata.Building;

/// <summary>
/// Turns the configured model into the final, validated, read-only model: classifies members, applies conventions
/// (MAP-1, MAP-4, MAP-10), discovers relationships (REL-1), resolves converters and type mappings (VAL-3, MAP-9),
/// binds constructors (MAP-5) and validates (MAP-11, CON-4).
/// </summary>
internal sealed class ModelFinalizer
{
    private readonly Model _model;
    private readonly DatabaseProvider _provider;
    private readonly List<string> _errors = [];
    // Navigations an explicit or discovered relationship already uses. Keyed by the member (unique per entity type): a set
    // of a reference type uses the framework's precompiled code, a set of tuples is JIT-compiled at start-up (PRD §9).
    private readonly HashSet<MemberEntry> _consumedNavigations = [];
    private readonly Dictionary<ForeignKey, RelationshipConfiguration> _relationships = [];
    private readonly NullabilityInfoContext _nullability = new();
    private readonly MicroContext? _buildingContext;

    private ModelFinalizer(Model model, DatabaseProvider provider, MicroContext? buildingContext)
    {
        _model = model;
        _provider = provider;
        _buildingContext = buildingContext;
    }

    /// <summary>Finalizes and validates <paramref name="model"/>.</summary>
    /// <param name="model">The configured model.</param>
    /// <param name="provider">The database provider.</param>
    /// <param name="buildingContext">The context instance whose <c>OnModelCreating</c> configured the model: query filters that reference it are rebound to the executing context (FLT-3).</param>
    public static void FinalizeModel(Model model, DatabaseProvider provider, MicroContext? buildingContext = null)
        => new ModelFinalizer(model, provider, buildingContext).Run();

    private void Run()
    {
        // M-5 (MAP-2): a class marked [NotMapped] is excluded like Ignore<T>(), unless it is configured with
        // Entity<T>() / ApplyConfiguration (Fluent API wins over data annotations, as in EF Core).
        foreach (var entityType in _model.EntityTypeList)
        {
            if (!entityType.IsConfiguredExplicitly && IsNotMappedType(entityType.ClrType))
            {
                _model.IgnoredTypes.Add(entityType.ClrType);
            }
        }

        foreach (var ignored in _model.IgnoredTypes)
        {
            _model.RemoveEntityType(ignored);
        }

        ClassifyMembers();
        ConfigureKeys();
        ConfigureRelationships();
        InheritKeyMappings();
        foreach (var entityType in _model.EntityTypeList)
        {
            FinalizeProperties(entityType, []);
        }

        FinalizeRelationships();
        foreach (var entityType in _model.EntityTypeList)
        {
            ConfigureTableAndColumns(entityType);
            BindConstructors(entityType);
        }

        ValidateFilters();
        ModelValidator.Validate(_model, _provider, _errors);

        if (_errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"EF Micro: the model for context '{_model.ContextName}' is invalid:{Environment.NewLine}"
                + string.Join(Environment.NewLine, _errors.Distinct().Select(e => "- " + e)));
        }

        _model.Freeze();
    }

    // ---------------------------------------------------------------- members

    private void ClassifyMembers()
    {
        var queue = new Queue<TypeBase>(_model.EntityTypeList);
        var seen = new HashSet<TypeBase>();
        while (queue.Count > 0)
        {
            var type = queue.Dequeue();
            if (!seen.Add(type))
            {
                continue;
            }

            foreach (var member in type.Members)
            {
                if (member.Kind == MemberKind.Unknown)
                {
                    member.Kind = Classify(type, member, queue);
                }

                switch (member.Kind)
                {
                    case MemberKind.Scalar:
                        type.GetOrCreateProperty(member.Name, explicitKind: false);
                        break;

                    case MemberKind.Complex:
                        if (FindComplexCycle(type, member.Name, Unwrap(member.ClrType)) is { } cycle)
                        {
                            // M-7: a complex type that contains itself would need infinitely many columns.
                            _errors.Add(
                                $"The complex property '{type.DisplayName}.{member.Name}' contains its own type '{TypeName(Unwrap(member.ClrType))}' ({cycle}). "
                                + "Complex types cannot be recursive (VAL-1): map the type as an entity type with a navigation, or exclude the property ([NotMapped] or Ignore).");
                            member.Kind = MemberKind.Ignored;
                            type.ComplexPropertyList.RemoveAll(c => c.Name == member.Name);
                            break;
                        }

                        var complex = type.ComplexPropertyList.Find(c => c.Name == member.Name)
                                      ?? type.GetOrCreateComplexProperty(member.Name, TypeDiscovery.ResolveMapped(Unwrap(member.ClrType)), explicitKind: false);
                        queue.Enqueue(complex.ComplexTypeInternal);
                        break;

                    case MemberKind.Navigation when type is ComplexType:
                        _errors.Add($"The property '{type.DisplayName}.{member.Name}' is a navigation inside a complex type. Complex types can contain only scalar and complex properties (VAL-1).");
                        member.Kind = MemberKind.Ignored;
                        break;

                    case MemberKind.Navigation:
                        var target = NavigationTargetType(member.ClrType);
                        if (_model.FindEntityTypeInternal(target) is null)
                        {
                            if (_model.IgnoredTypes.Contains(target))
                            {
                                member.Kind = MemberKind.Ignored;
                                break;
                            }

                            queue.Enqueue(_model.GetOrAddEntityType(TypeDiscovery.ResolveMapped(target)));
                        }

                        break;
                }
            }
        }
    }

    /// <summary>
    /// M-3: a get-only property with no setter, no backing field and no constructor parameter to bind it to (a computed
    /// property such as <c>FullName =&gt; First + " " + Last</c>) is not mapped by convention, as in EF Core. Fluent API
    /// configuration still maps it (and then needs a constructor parameter). Generated and reflected members use the same
    /// rule: whether the member can be set, and the constructors' parameter names.
    /// </summary>
    private static bool IsComputed(TypeBase owner, MemberEntry member)
    {
        if (member.Property is null || member.IsKindExplicit)
        {
            return false;
        }

        var canSet = owner.Generated?.FindMember(member.Name) is { } generated ? generated.CanSet : member.CanSetByReflection;
        if (canSet)
        {
            return false;
        }

        if (owner.Generated?.Constructors is { } constructors)
        {
            return !constructors.Any(c => c.ParameterNames.Any(n => string.Equals(n, member.Name, StringComparison.OrdinalIgnoreCase)));
        }

        return !owner.ClrType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Any(c => c.GetParameters().Any(p => string.Equals(p.Name, member.Name, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// The path (e.g. <c>Node -&gt; Child</c>) when <paramref name="complexClrType"/> is <paramref name="owner"/>'s type or
    /// the type of one of the complex properties that contain it; otherwise <see langword="null"/>.
    /// </summary>
    private static string? FindComplexCycle(TypeBase owner, string memberName, Type complexClrType)
    {
        var path = new List<string> { memberName };
        for (TypeBase? current = owner; current is not null; current = (current as ComplexType)?.Owner.DeclaringTypeBase)
        {
            if (Unwrap(current.ClrType) == complexClrType)
            {
                path.Insert(0, TypeName(current.ClrType));
                return string.Join(" -> ", path);
            }

            if (current is ComplexType nested)
            {
                path.Insert(0, nested.Owner.Name);
            }
        }

        return null;
    }

    private MemberKind Classify(TypeBase owner, MemberEntry member, Queue<TypeBase> queue)
    {
        var type = Unwrap(member.ClrType);
        if (_model.IgnoredTypes.Contains(type))
        {
            return MemberKind.Ignored;
        }

        if (IsScalarType(type))
        {
            return IsComputed(owner, member) ? MemberKind.Ignored : MemberKind.Scalar;
        }

        if (IsNotMappedType(TypeDiscovery.TryGetCollectionElementType(member.ClrType, out var notMappedElement) ? notMappedElement : type))
        {
            return MemberKind.Ignored;
        }

        if (IsComplexType(type))
        {
            return IsComputed(owner, member) ? MemberKind.Ignored : MemberKind.Complex;
        }

        if (owner is EntityType)
        {
            if (TypeDiscovery.TryGetCollectionElementType(member.ClrType, out var element))
            {
                if (_model.IgnoredTypes.Contains(element))
                {
                    return MemberKind.Ignored;
                }

                if (IsEntityCandidate(element))
                {
                    if (_model.FindEntityTypeInternal(element) is null)
                    {
                        queue.Enqueue(_model.GetOrAddEntityType(TypeDiscovery.ResolveMapped(element)));
                    }

                    return MemberKind.Navigation;
                }
            }
            else if (IsEntityCandidate(type))
            {
                if (_model.FindEntityTypeInternal(type) is null)
                {
                    queue.Enqueue(_model.GetOrAddEntityType(TypeDiscovery.ResolveMapped(type)));
                }

                return MemberKind.Navigation;
            }
        }

        _errors.Add(
            $"The property '{owner.DisplayName}.{member.Name}' of type '{TypeName(member.ClrType)}' cannot be mapped. "
            + "Configure a value converter (HasConversion, or ConfigureConventions with Properties<T>().HaveConversion), "
            + "mark the type as a complex type ([ComplexType] or ComplexProperty), or exclude the property ([NotMapped] or Ignore).");
        return MemberKind.Ignored;
    }

    private bool IsScalarType(Type type)
        => _model.Configuration.Find(type) is { } configuration && (configuration.Converter is not null || configuration.ConversionError is not null)
           || _model.TypeMappingSource.FindMapping(type) is not null;

    private bool IsComplexType(Type type)
        => _model.Configuration.ComplexTypes.Contains(type) || (MayHaveTypeAttributes(type) && type.IsDefined(typeof(ComplexTypeAttribute), inherit: true));

    /// <summary>
    /// Whether <paramref name="type"/> may declare mapping attributes: <see langword="false"/> when generated code says it
    /// and its base types declare none (<see cref="Internal.GeneratedEntityInfo.MayHaveTypeAttributes"/>).
    /// </summary>
    private static bool MayHaveTypeAttributes(Type type)
        => Internal.GeneratedCodeRegistry.FindEntity(type) is not { MayHaveTypeAttributes: false };

    private bool IsEntityCandidate(Type type)
        => type.IsClass
           && type != typeof(string)
           && !type.IsAbstract
           && !type.IsGenericType
           && !type.IsArray
           && !IsInSystemNamespace(type)
           && !IsComplexType(type)
           && !IsScalarType(type);

    /// <summary>A class with <c>[NotMapped]</c> that is not configured with the Fluent API (M-5).</summary>
    private bool IsNotMappedType(Type type)
        => MayHaveTypeAttributes(type)
           && type.IsDefined(typeof(NotMappedAttribute), inherit: true)
           && _model.FindEntityTypeInternal(type) is not { IsConfiguredExplicitly: true };

    /// <summary>BCL types: the <c>System</c> namespace and its children only (M-6: not <c>SystemsDomain</c>), as the generator.</summary>
    private static bool IsInSystemNamespace(Type type)
        => type.Namespace is { } ns && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal));

    private static Type NavigationTargetType(Type type)
        => TypeDiscovery.TryGetCollectionElementType(type, out var element) ? element : Unwrap(type);

    // ---------------------------------------------------------------- keys

    private void ConfigureKeys()
    {
        foreach (var entityType in _model.EntityTypeList)
        {
            var mayHaveAttributes = entityType.Generated is not { MayHaveTypeAttributes: false };
            var keyless = entityType.ConfiguredIsKeyless ?? (mayHaveAttributes && entityType.ClrType.IsDefined(typeof(KeylessAttribute), inherit: true));
            if (keyless)
            {
                continue;
            }

            var names = entityType.ConfiguredKey ?? (mayHaveAttributes ? entityType.ClrType.GetCustomAttribute<PrimaryKeyAttribute>(inherit: true)?.PropertyNames : null);
            if (names is null)
            {
                var keyMembers = entityType.Members.Where(m => m.Kind == MemberKind.Scalar && m.HasAttribute<KeyAttribute>()).ToList();
                if (keyMembers.Count > 1)
                {
                    _errors.Add($"The entity type '{entityType.DisplayName}' has [Key] on several properties. Use [PrimaryKey(...)] on the class or HasKey(e => new {{ ... }}) to define a composite key.");
                    continue;
                }

                if (keyMembers.Count == 1)
                {
                    names = [keyMembers[0].Name];
                }
            }

            names ??= entityType.Members.FirstOrDefault(m => m.Kind == MemberKind.Scalar && string.Equals(m.Name, "Id", StringComparison.OrdinalIgnoreCase)) is { } id
                ? [id.Name]
                : entityType.Members.FirstOrDefault(m => m.Kind == MemberKind.Scalar && string.Equals(m.Name, entityType.ClrType.Name + "Id", StringComparison.OrdinalIgnoreCase)) is { } typeId
                    ? [typeId.Name]
                    : null;

            if (names is null)
            {
                _errors.Add(
                    $"The entity type '{entityType.DisplayName}' has no primary key. Add an 'Id' or '{entityType.ClrType.Name}Id' property, "
                    + "configure one with [Key], [PrimaryKey] or HasKey, or mark the type keyless with [Keyless] or HasNoKey() (keyless types are read-only).");
                continue;
            }

            var properties = new List<Property>();
            foreach (var name in names)
            {
                var member = entityType.FindMember(name);
                if (member is null || member.Kind != MemberKind.Scalar)
                {
                    _errors.Add($"The key property '{entityType.DisplayName}.{name}' was not found or is not a mapped scalar property.");
                    continue;
                }

                var property = entityType.GetOrCreateProperty(name, explicitKind: false);
                property.IsPrimaryKey = true;
                properties.Add(property);
            }

            if (properties.Count == names.Count)
            {
                entityType.PrimaryKeyInternal = new Key(entityType, properties);
            }
        }
    }

    // ---------------------------------------------------------------- relationships

    private void ConfigureRelationships()
    {
        foreach (var configuration in _model.Relationships)
        {
            CreateRelationship(configuration);
        }

        foreach (var entityType in _model.EntityTypeList.ToList())
        {
            foreach (var member in entityType.Members)
            {
                if (member.Kind == MemberKind.Navigation && !_consumedNavigations.Contains(member))
                {
                    DiscoverRelationship(entityType, member);
                }
            }
        }
    }

    private void DiscoverRelationship(EntityType entityType, MemberEntry navigation)
    {
        var isCollection = TypeDiscovery.TryGetCollectionElementType(navigation.ClrType, out _);
        var target = _model.FindEntityTypeInternal(NavigationTargetType(navigation.ClrType));
        if (target is null)
        {
            return;
        }

        MemberEntry? inverse = null;
        var inverseName = navigation.GetAttribute<InversePropertyAttribute>()?.Property;
        if (inverseName is not null)
        {
            inverse = target.FindMember(inverseName);
            if (inverse is null || inverse.Kind != MemberKind.Navigation || NavigationTargetType(inverse.ClrType) != entityType.ClrType)
            {
                _errors.Add($"[InverseProperty(\"{inverseName}\")] on '{entityType.DisplayName}.{navigation.Name}' does not name a navigation on '{target.DisplayName}' that points back to '{entityType.DisplayName}'.");
                _consumedNavigations.Add(navigation);
                return;
            }
        }
        else
        {
            var candidates = target.Members
                .Where(m => m.Kind == MemberKind.Navigation
                            && !(target == entityType && m == navigation)
                            && !_consumedNavigations.Contains(m)
                            && NavigationTargetType(m.ClrType) == entityType.ClrType
                            && (m.GetAttribute<InversePropertyAttribute>() is not { } attribute || attribute.Property == navigation.Name))
                .ToList();

            // M-9: an [InverseProperty] on the other side that names this navigation pairs them, whatever else is there.
            var claimed = candidates.Where(m => m.GetAttribute<InversePropertyAttribute>()?.Property == navigation.Name).ToList();

            // Navigations in this direction that convention would have to pair too. A self-referencing type has both
            // directions in one list: the inverse candidates are not counted again, and neither are navigations that
            // an [InverseProperty] on the other side already claims.
            var sameDirection = entityType.Members
                .Where(m => m.Kind == MemberKind.Navigation
                            && !_consumedNavigations.Contains(m)
                            && NavigationTargetType(m.ClrType) == target.ClrType
                            && m.GetAttribute<InversePropertyAttribute>() is null
                            && !candidates.Contains(m)
                            && !target.Members.Any(o => o.Kind == MemberKind.Navigation
                                                        && NavigationTargetType(o.ClrType) == entityType.ClrType
                                                        && o.GetAttribute<InversePropertyAttribute>()?.Property == m.Name))
                .ToList();
            if (!sameDirection.Contains(navigation))
            {
                sameDirection.Add(navigation);
            }

            if (claimed.Count == 1)
            {
                inverse = claimed[0];
            }
            else if (candidates.Count == 1 && sameDirection.Count == 1)
            {
                inverse = candidates[0];
            }
            else if (candidates.Count > 0 && (candidates.Count > 1 || sameDirection.Count > 1))
            {
                _errors.Add(
                    $"The navigation '{entityType.DisplayName}.{navigation.Name}' has an ambiguous inverse on '{target.DisplayName}' "
                    + $"({string.Join(", ", candidates.Select(c => c.Name))})"
                    + (sameDirection.Count > 1 ? $"; '{entityType.DisplayName}' has {sameDirection.Count} navigations to '{target.DisplayName}' ({string.Join(", ", sameDirection.Select(c => c.Name))})" : string.Empty)
                    + ". Use [InverseProperty] or configure the relationship with HasOne/HasMany.");

                // The navigations involved are reported here, not again as relationships without a foreign key.
                foreach (var involved in sameDirection)
                {
                    _consumedNavigations.Add(involved);
                }

                foreach (var involved in candidates)
                {
                    _consumedNavigations.Add(involved);
                }

                return;
            }
        }

        var inverseIsCollection = inverse is not null && TypeDiscovery.TryGetCollectionElementType(inverse.ClrType, out _);
        if (isCollection && inverseIsCollection)
        {
            _errors.Add(
                $"The navigations '{entityType.DisplayName}.{navigation.Name}' and '{target.DisplayName}.{inverse!.Name}' form a many-to-many relationship. "
                + "Skip navigations are not supported; map an explicit join entity with two one-to-many relationships (REL-7).");
            _consumedNavigations.Add(navigation);
            _consumedNavigations.Add(inverse);
            return;
        }

        RelationshipConfiguration configuration;
        if (isCollection)
        {
            configuration = new RelationshipConfiguration
            {
                Principal = entityType,
                Dependent = target,
                PrincipalToDependent = navigation.Name,
                DependentToPrincipal = inverse?.Name,
            };
        }
        else if (inverse is null || inverseIsCollection)
        {
            configuration = new RelationshipConfiguration
            {
                Principal = target,
                Dependent = entityType,
                DependentToPrincipal = navigation.Name,
                PrincipalToDependent = inverse?.Name,
            };
        }
        else
        {
            configuration = new RelationshipConfiguration
            {
                Principal = target,
                Dependent = entityType,
                DependentToPrincipal = navigation.Name,
                PrincipalToDependent = inverse.Name,
                IsUnique = true,
                IsDependentKnown = false,
            };
        }

        CreateRelationship(configuration);
    }

    private void CreateRelationship(RelationshipConfiguration configuration)
    {
        MarkConsumed(configuration);

        if (!configuration.IsDependentKnown)
        {
            var swapped = new RelationshipConfiguration
            {
                Principal = configuration.Dependent,
                Dependent = configuration.Principal,
                DependentToPrincipal = configuration.PrincipalToDependent,
                PrincipalToDependent = configuration.DependentToPrincipal,
                IsUnique = true,
                ForeignKeyProperties = configuration.ForeignKeyProperties,
                IsRequired = configuration.IsRequired,
            };
            var direct = configuration.Principal.PrimaryKeyInternal is { } k1 ? FindForeignKeyProperties(configuration, k1, reportErrors: false) : null;
            var reverse = swapped.Principal.PrimaryKeyInternal is { } k2 ? FindForeignKeyProperties(swapped, k2, reportErrors: false) : null;
            if (direct is null && reverse is not null)
            {
                configuration = swapped;
            }
            else if (direct is null || reverse is not null)
            {
                _errors.Add(
                    $"Cannot determine the dependent side of the one-to-one relationship between '{configuration.Dependent.DisplayName}.{configuration.DependentToPrincipal}' "
                    + $"and '{configuration.Principal.DisplayName}.{configuration.PrincipalToDependent}'. Configure it with HasOne(...).WithOne(...).HasForeignKey<TDependent>(...) or [ForeignKey].");
                return;
            }
        }

        var principal = configuration.Principal;
        var dependent = configuration.Dependent;
        var principalKey = principal.PrimaryKeyInternal;
        if (principalKey is null)
        {
            _errors.Add($"The relationship from '{dependent.DisplayName}' to '{principal.DisplayName}' needs a primary key on '{principal.DisplayName}'.");
            return;
        }

        if (configuration.PrincipalKeyProperties is { } principalKeyNames
            && !principalKeyNames.SequenceEqual(principalKey.PropertyList.Select(p => p.Name), StringComparer.Ordinal))
        {
            _errors.Add($"HasPrincipalKey on the relationship from '{dependent.DisplayName}' to '{principal.DisplayName}' names properties other than the primary key. Alternate keys are not supported in V1.");
            return;
        }

        var foreignKeyProperties = FindForeignKeyProperties(configuration, principalKey, reportErrors: true);
        if (foreignKeyProperties is null)
        {
            return;
        }

        var foreignKey = new ForeignKey
        {
            PropertyList = foreignKeyProperties,
            PrincipalKeyInternal = principalKey,
            Dependent = dependent,
            Principal = principal,
            IsUnique = configuration.IsUnique,
        };

        foreach (var property in foreignKeyProperties)
        {
            property.IsForeignKey = true;
        }

        if (configuration.DependentToPrincipal is { } toPrincipal)
        {
            var member = dependent.GetMember(toPrincipal);
            if (Unwrap(member.ClrType) != principal.ClrType)
            {
                _errors.Add($"The navigation '{dependent.DisplayName}.{toPrincipal}' is of type '{TypeName(member.ClrType)}', not '{principal.DisplayName}'.");
                return;
            }

            if (IsInOtherRelationship(dependent, toPrincipal))
            {
                return;
            }

            member.Kind = MemberKind.Navigation;
            var navigation = new Navigation(member, dependent, principal, isCollection: false, foreignKey, isOnDependent: true, new LazyAccessor(dependent, member));
            dependent.NavigationList.Add(navigation);
            foreignKey.DependentToPrincipalInternal = navigation;
        }

        if (configuration.PrincipalToDependent is { } toDependent)
        {
            var member = principal.GetMember(toDependent);
            var isCollection = TypeDiscovery.TryGetCollectionElementType(member.ClrType, out var element);
            if (isCollection == configuration.IsUnique || (isCollection ? element : Unwrap(member.ClrType)) != dependent.ClrType)
            {
                _errors.Add(
                    $"The navigation '{principal.DisplayName}.{toDependent}' of type '{TypeName(member.ClrType)}' does not match the relationship: expected "
                    + (configuration.IsUnique ? $"a reference to '{dependent.DisplayName}'." : $"a collection of '{dependent.DisplayName}'."));
                return;
            }

            if (IsInOtherRelationship(principal, toDependent))
            {
                return;
            }

            member.Kind = MemberKind.Navigation;
            var navigation = new Navigation(member, principal, dependent, isCollection, foreignKey, isOnDependent: false, new LazyAccessor(principal, member));
            principal.NavigationList.Add(navigation);
            foreignKey.PrincipalToDependentInternal = navigation;
        }

        dependent.ForeignKeyList.Add(foreignKey);
        principal.ReferencingForeignKeyList.Add(foreignKey);
        _relationships[foreignKey] = configuration;
    }

    /// <summary>Reports a navigation that two configured relationships use with different inverses: only one of them could be loaded.</summary>
    private bool IsInOtherRelationship(EntityType entityType, string navigation)
    {
        if (entityType.FindNavigation(navigation) is not Navigation existing)
        {
            return false;
        }

        _errors.Add(
            $"The navigation '{entityType.DisplayName}.{navigation}' is configured in two relationships"
            + (existing.Inverse is { } inverse ? $", one of them with the inverse '{((EntityType)inverse.DeclaringEntityType).DisplayName}.{inverse.Name}'" : string.Empty)
            + ". A navigation belongs to one relationship: remove one of the two HasOne/HasMany calls.");
        return true;
    }

    private void MarkConsumed(RelationshipConfiguration configuration)
    {
        if (configuration.DependentToPrincipal is not null)
        {
            Consume(configuration.Dependent, configuration.DependentToPrincipal);
        }

        if (configuration.PrincipalToDependent is not null)
        {
            Consume(configuration.Principal, configuration.PrincipalToDependent);
        }
    }

    private void Consume(EntityType entityType, string navigation)
    {
        if (entityType.FindMember(navigation) is { } member)
        {
            _consumedNavigations.Add(member);
        }
    }

    private List<Property>? FindForeignKeyProperties(RelationshipConfiguration configuration, Key principalKey, bool reportErrors)
    {
        var dependent = configuration.Dependent;
        var principal = configuration.Principal;
        IReadOnlyList<string>? names = configuration.ForeignKeyProperties;

        if (names is null && configuration.DependentToPrincipal is { } toPrincipal
            && dependent.FindMember(toPrincipal)?.GetAttribute<ForeignKeyAttribute>() is { } onDependentNavigation)
        {
            names = SplitNames(onDependentNavigation.Name);
        }

        if (names is null && configuration.PrincipalToDependent is { } toDependent
            && principal.FindMember(toDependent)?.GetAttribute<ForeignKeyAttribute>() is { } onPrincipalNavigation)
        {
            names = SplitNames(onPrincipalNavigation.Name);
        }

        if (names is null && configuration.DependentToPrincipal is { } navigationName)
        {
            var annotated = dependent.Members
                .Where(m => m.Kind == MemberKind.Scalar && m.GetAttribute<ForeignKeyAttribute>()?.Name == navigationName)
                .Select(m => m.Name)
                .ToList();
            if (annotated.Count > 1)
            {
                // Nothing tells their order in the composite key, and a wrong one joins unrelated rows.
                _errors.Add(
                    $"Several properties of '{dependent.DisplayName}' ({string.Join(", ", annotated)}) have [ForeignKey(\"{navigationName}\")], which does not say how they match the principal key of '{principal.DisplayName}'. "
                    + $"For a composite foreign key, put the attribute on the navigation with the properties in key order ([ForeignKey(\"{string.Join(", ", annotated)}\")]), or use HasForeignKey.");
                return null;
            }

            if (annotated.Count > 0)
            {
                names = annotated;
            }
        }

        if (names is not null)
        {
            var result = new List<Property>();
            foreach (var name in names)
            {
                var member = dependent.FindMember(name);
                if (member is null || member.Kind != MemberKind.Scalar)
                {
                    if (reportErrors)
                    {
                        _errors.Add($"The foreign key property '{dependent.DisplayName}.{name}' was not found or is not a mapped scalar property.");
                    }

                    return null;
                }

                result.Add(dependent.GetOrCreateProperty(name, explicitKind: false));
            }

            return CheckForeignKey(configuration, principalKey, result, reportErrors);
        }

        var prefixes = new List<string>();
        if (configuration.DependentToPrincipal is not null)
        {
            prefixes.Add(configuration.DependentToPrincipal);
        }

        prefixes.Add(principal.ClrType.Name);

        string? taken = null;
        ForeignKey? takenBy = null;
        string? primaryKeyMatch = null;
        foreach (var prefix in prefixes)
        {
            var result = new List<Property>();
            foreach (var keyProperty in principalKey.PropertyList)
            {
                var candidates = ForeignKeyCandidates(prefix, principal, principalKey, keyProperty);
                var match = candidates
                    .Select(c => dependent.Members.FirstOrDefault(m => m.Kind == MemberKind.Scalar && string.Equals(m.Name, c, StringComparison.OrdinalIgnoreCase)))
                    .FirstOrDefault(m => m is not null);
                if (match is null)
                {
                    break;
                }

                // S-4: a property found by convention is never shared with another relationship. It is taken when an
                // existing foreign key uses it, or, when it was not found through this navigation's own name, when
                // another navigation to the same principal claims it through its name (so declaration order does not
                // decide which navigation keeps it).
                var owner = dependent.ForeignKeyList.Find(fk => fk.PropertyList.Any(p => p.Name == match.Name));
                if (owner is not null || IsClaimedByAnotherNavigation(configuration, principalKey, keyProperty, match))
                {
                    if (taken is null)
                    {
                        (taken, takenBy) = (match.Name, owner);
                    }

                    break;
                }

                result.Add(dependent.GetOrCreateProperty(match.Name, explicitKind: false));
            }

            if (result.Count != principalKey.PropertyList.Count)
            {
                continue;
            }

            if (!configuration.IsUnique && dependent.PrimaryKeyInternal is { } dependentKey && dependentKey.PropertyList.SequenceEqual(result))
            {
                primaryKeyMatch ??= string.Join(", ", result.Select(p => p.Name));
                continue;
            }

            return CheckForeignKey(configuration, principalKey, result, reportErrors);
        }

        if (reportErrors)
        {
            var expected = principalKey.PropertyList.Count == 1
                ? $"'{(configuration.DependentToPrincipal ?? principal.ClrType.Name) + principalKey.PropertyList[0].Name}'"
                : "properties matching the principal key";
            // M-9: when the only match is the dependent's primary key, say so instead of asking to add it.
            var advice = primaryKeyMatch is not null
                ? $"'{dependent.DisplayName}.{primaryKeyMatch}' matches by name but is the primary key of '{dependent.DisplayName}', which cannot also be the foreign key of a one-to-many relationship (each principal could have only one dependent): "
                  + "add a separate foreign key property and configure it with HasForeignKey or [ForeignKey], or configure a one-to-one relationship."
                : takenBy is not null && takenBy.Principal != principal
                ? $"'{dependent.DisplayName}.{taken}' matches by name but belongs to the foreign key ({string.Join(", ", takenBy.PropertyList.Select(p => p.Name))}) of the relationship to '{takenBy.Principal.DisplayName}', "
                  + "and a foreign key property is not shared by convention. To share it, configure this relationship with HasForeignKey or [ForeignKey] too; otherwise add a separate foreign key property."
                : $"add {expected} to '{dependent.DisplayName}', or configure it with HasForeignKey or [ForeignKey].";
            _errors.Add(
                $"The relationship between '{dependent.DisplayName}' and '{principal.DisplayName}'"
                + (configuration.DependentToPrincipal is { } n ? $" (navigation '{dependent.DisplayName}.{n}')" : configuration.PrincipalToDependent is { } p ? $" (navigation '{principal.DisplayName}.{p}')" : string.Empty)
                + $" has no foreign key property. EF Micro requires an explicit FK property (no shadow FKs, REL-1): {advice}"
                + (taken is null || (takenBy is not null && takenBy.Principal != principal) ? string.Empty : $" ('{dependent.DisplayName}.{taken}' matches by name but is the foreign key of another navigation to '{principal.DisplayName}'; a foreign key property is not shared by convention.)"));
        }

        return null;
    }

    /// <summary>The dependent property names that match <paramref name="keyProperty"/> for a navigation or type-name <paramref name="prefix"/>.</summary>
    private static List<string> ForeignKeyCandidates(string prefix, EntityType principal, Key principalKey, Property keyProperty)
    {
        var candidates = new List<string> { prefix + keyProperty.Name };
        if (principalKey.PropertyList.Count == 1)
        {
            candidates.Add(prefix + "Id");
            if (keyProperty.Name.StartsWith(principal.ClrType.Name, StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(keyProperty.Name);
            }
        }

        return candidates;
    }

    private static bool IsClaimedByAnotherNavigation(RelationshipConfiguration configuration, Key principalKey, Property keyProperty, MemberEntry match)
    {
        bool NamedAfter(string navigation)
            => ForeignKeyCandidates(navigation, configuration.Principal, principalKey, keyProperty)
                .Take(principalKey.PropertyList.Count == 1 ? 2 : 1)
                .Any(c => string.Equals(c, match.Name, StringComparison.OrdinalIgnoreCase));

        if (configuration.DependentToPrincipal is { } own && NamedAfter(own))
        {
            return false;
        }

        return configuration.Dependent.Members.Any(m => m.Kind == MemberKind.Navigation
                                                        && m.Name != configuration.DependentToPrincipal
                                                        && !TypeDiscovery.TryGetCollectionElementType(m.ClrType, out _)
                                                        && NavigationTargetType(m.ClrType) == configuration.Principal.ClrType
                                                        && NamedAfter(m.Name));
    }

    private List<Property>? CheckForeignKey(RelationshipConfiguration configuration, Key principalKey, List<Property> properties, bool reportErrors)
    {
        if (properties.Count != principalKey.PropertyList.Count)
        {
            if (reportErrors)
            {
                _errors.Add($"The foreign key {configuration.Dependent.DisplayName}({string.Join(", ", properties.Select(p => p.Name))}) has {properties.Count} properties but the principal key of '{configuration.Principal.DisplayName}' has {principalKey.PropertyList.Count}.");
            }

            return null;
        }

        for (var i = 0; i < properties.Count; i++)
        {
            if (Unwrap(properties[i].ClrType) != Unwrap(principalKey.PropertyList[i].ClrType))
            {
                if (reportErrors)
                {
                    _errors.Add(
                        $"The foreign key property '{properties[i].DisplayName}' is of type '{TypeName(properties[i].ClrType)}' but the principal key property "
                        + $"'{principalKey.PropertyList[i].DisplayName}' is of type '{TypeName(principalKey.PropertyList[i].ClrType)}'.");
                }

                return null;
            }
        }

        return properties;
    }

    /// <summary>
    /// A foreign key property stores what its principal key property stores: without a conversion of its own, it gets the
    /// conversion and the column facets of the key, through any chain of keys that are foreign keys themselves.
    /// </summary>
    private void InheritKeyMappings()
    {
        var done = new HashSet<Property>();
        foreach (var foreignKey in _relationships.Keys)
        {
            foreach (var property in foreignKey.PropertyList)
            {
                Inherit(property);
            }
        }

        void Inherit(Property property)
        {
            if (!done.Add(property))
            {
                return;
            }

            var typeConfiguration = _model.Configuration.Find(property.ClrType);
            var hasOwnConversion = property.IsConversionConfigured || typeConfiguration is { Converter: not null } or { ConversionError: not null };
            foreach (var foreignKey in _relationships.Keys)
            {
                for (var i = 0; i < foreignKey.PropertyList.Count; i++)
                {
                    if (foreignKey.PropertyList[i] != property)
                    {
                        continue;
                    }

                    var key = foreignKey.PrincipalKeyInternal.PropertyList[i];
                    Inherit(key);
                    if (hasOwnConversion)
                    {
                        continue;
                    }

                    property.ConfiguredConverter ??= key.ConfiguredConverter;
                    property.IsConversionConfigured |= property.ConfiguredConverter is not null;
                    property.ConfiguredColumnType ??= typeConfiguration?.ColumnType ?? key.ConfiguredColumnType;
                    property.ConfiguredMaxLength ??= typeConfiguration?.MaxLength ?? key.ConfiguredMaxLength;
                    property.ConfiguredPrecision ??= typeConfiguration?.Precision ?? key.ConfiguredPrecision;
                    property.ConfiguredScale ??= typeConfiguration?.Scale ?? key.ConfiguredScale;
                    property.ConfiguredIsUnicode ??= typeConfiguration?.IsUnicode ?? key.ConfiguredIsUnicode;
                }
            }
        }
    }

    private void FinalizeRelationships()
    {
        foreach (var (foreignKey, configuration) in _relationships)
        {
            var requiredNavigation = foreignKey.DependentToPrincipalInternal?.Member.HasAttribute<RequiredAttribute>() == true;
            foreignKey.IsRequired = configuration.IsRequired ?? (requiredNavigation || foreignKey.PropertyList.All(p => !p.IsNullable));
        }
    }

    // ---------------------------------------------------------------- properties

    private void FinalizeProperties(TypeBase type, IReadOnlyList<ComplexProperty> path)
    {
        foreach (var property in type.PropertyList)
        {
            FinalizeProperty(type, property, path);
        }

        foreach (var complex in type.ComplexPropertyList)
        {
            if (complex.ConfiguredIsRequired == false && complex.ClrType.IsValueType && Nullable.GetUnderlyingType(complex.ClrType) is null)
            {
                _errors.Add(
                    $"The complex property '{type.DisplayName}.{complex.Name}' is configured as optional (IsRequired(false)), but its type '{TypeName(complex.ClrType)}' cannot hold null (M-12). "
                    + $"Declare it as '{TypeName(complex.ClrType)}?', or remove IsRequired(false).");
            }

            complex.IsNullable = complex.ConfiguredIsRequired == true
                ? false
                : complex.ConfiguredIsRequired == false || (complex.ClrType.IsValueType ? Nullable.GetUnderlyingType(complex.ClrType) is not null : IsReferenceNullable(type, complex.Member));
            complex.AccessorSource = new LazyAccessor(type, complex.Member);
            FinalizeProperties(complex.ComplexTypeInternal, [.. path, complex]);
        }
    }

    private void FinalizeProperty(TypeBase type, Property property, IReadOnlyList<ComplexProperty> path)
    {
        property.ComplexPath = path.ToArray();
        var clrType = Unwrap(property.ClrType);

        var inferredNullable = property.ClrType.IsValueType ? Nullable.GetUnderlyingType(property.ClrType) is not null : IsReferenceNullable(type, property.Member);
        property.IsNullable = property.ConfiguredIsNullable ?? inferredNullable;
        if (property.ConfiguredIsNullable == true && !property.IsPrimaryKey && property.ClrType.IsValueType && Nullable.GetUnderlyingType(property.ClrType) is null)
        {
            _errors.Add(
                $"The property '{property.DisplayName}' is configured as optional (IsRequired(false)), but its type '{TypeName(property.ClrType)}' cannot hold null (M-12). "
                + $"Declare it as '{TypeName(property.ClrType)}?', or remove IsRequired(false).");
        }

        if (property.IsPrimaryKey)
        {
            if (property.ConfiguredIsNullable == true || Nullable.GetUnderlyingType(property.ClrType) is not null)
            {
                _errors.Add($"The key property '{property.DisplayName}' cannot be nullable.");
            }

            property.IsNullable = false;
        }

        var typeConfiguration = _model.Configuration.Find(clrType);
        var converter = property.IsConversionConfigured ? property.ConfiguredConverter : typeConfiguration?.Converter;
        var conversionError = property.IsConversionConfigured ? property.ConversionError : typeConfiguration?.ConversionError;
        if (conversionError is not null)
        {
            _errors.Add($"The conversion configured for '{property.DisplayName}' is invalid: {conversionError}");
        }

        if (converter is not null && converter.ModelClrType != clrType)
        {
            _errors.Add($"The value converter configured for '{property.DisplayName}' converts '{TypeName(converter.ModelClrType)}', but the property is of type '{TypeName(property.ClrType)}'.");
            converter = null;
        }

        property.ConfiguredColumnType ??= typeConfiguration?.ColumnType;
        property.MaxLength = property.ConfiguredMaxLength ?? typeConfiguration?.MaxLength;
        property.Precision = property.ConfiguredPrecision ?? typeConfiguration?.Precision;
        property.Scale = property.ConfiguredScale ?? typeConfiguration?.Scale;
        property.IsUnicode = property.ConfiguredIsUnicode ?? typeConfiguration?.IsUnicode;

        var key = property.DeclaringTypeBase is EntityType entityType ? entityType.PrimaryKeyInternal : null;
        ValueGenerated valueGenerated;
        if (property.ConfiguredValueGenerated is { } configured)
        {
            valueGenerated = configured;
        }
        else if (property.ConfiguredIsRowVersion)
        {
            valueGenerated = ValueGenerated.OnAddOrUpdate;
        }
        else if (property.IsPrimaryKey && key?.PropertyList.Count == 1 && !property.IsForeignKey && path.Count == 0
                 && (converter is null || clrType == typeof(Guid)) // a Guid is generated here, before it is converted
                 && (clrType == typeof(int) || clrType == typeof(long) || clrType == typeof(short) || clrType == typeof(Guid)))
        {
            valueGenerated = ValueGenerated.OnAdd;
        }
        else
        {
            valueGenerated = ValueGenerated.Never;
        }

        property.ValueGenerated = valueGenerated;
        property.IsClientGenerated = valueGenerated == ValueGenerated.OnAdd && clrType == typeof(Guid);

        if (property.ConfiguredIsRowVersion)
        {
            property.ConcurrencyTokenKind = ConcurrencyTokenKind.RowVersion;
        }
        else if (property.ConfiguredIsConcurrencyToken)
        {
            if (valueGenerated == ValueGenerated.OnAddOrUpdate)
            {
                property.ConcurrencyTokenKind = ConcurrencyTokenKind.RowVersion;
            }
            else if ((clrType == typeof(int) || clrType == typeof(long)) && converter is null)
            {
                property.ConcurrencyTokenKind = ConcurrencyTokenKind.VersionCounter;
                if (property.IsNullable)
                {
                    _errors.Add(
                        $"The version counter '{property.DisplayName}' can be null, and NULL cannot be incremented (CON-2). "
                        + $"Declare it as '{TypeName(clrType)}', or as required ([Required] or IsRequired()), with a column that is NOT NULL.");
                }
            }
            else
            {
                _errors.Add(
                    $"The concurrency token '{property.DisplayName}' is an ordinary column of type '{TypeName(property.ClrType)}'. Without change tracking there is no original value to compare, "
                    + "so EF Micro supports only database-generated tokens ([Timestamp]/IsRowVersion(), or PostgreSQL xmin) and int/long version counters ([ConcurrencyCheck] on an int or long property) (CON-4).");
            }
        }

        var providerType = converter?.ProviderClrType ?? clrType;
        var mapping = _model.TypeMappingSource.FindMapping(new TypeMappingInfo(
            providerType,
            property.ConfiguredColumnType,
            property.MaxLength,
            property.Precision,
            property.Scale,
            property.IsUnicode,
            property.ConfiguredIsRowVersion,
            property.IsPrimaryKey || property.IsForeignKey));
        if (mapping is null)
        {
            _errors.Add(
                $"The property '{property.DisplayName}' of type '{TypeName(property.ClrType)}' cannot be mapped by the {_provider.Name} provider"
                + (converter is not null ? $" (its converter produces '{TypeName(providerType)}')" : string.Empty) + ". Configure a value converter to a supported type.");
        }
        else
        {
            property.ValueConverter = converter;
            property.TypeMapping = mapping.WithConverter(converter);
        }

        property.AccessorSource = new LazyAccessor(type, property.Member);
    }

    private bool IsReferenceNullable(TypeBase type, MemberEntry member)
    {
        // Generated code knows the compiler's annotation; NullabilityInfoContext is disabled by default in trimmed apps.
        switch (type.Generated?.FindMember(member.Name)?.Nullability)
        {
            case Internal.GeneratedNullability.NotNull:
                return false;
            case Internal.GeneratedNullability.Nullable:
                return true;
        }

        if (member.Property is null)
        {
            return true;
        }

        try
        {
            return _nullability.Create(member.Property).ReadState != NullabilityState.NotNull;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    // ---------------------------------------------------------------- tables, columns

    private void ConfigureTableAndColumns(EntityType entityType)
    {
        var convention = _model.NamingConvention;
        // Precedence as in EF Core: Fluent API, then [Table] (used verbatim), then the naming convention.
        var tableAttribute = entityType.Generated is { MayHaveTypeAttributes: false }
            ? null
            : entityType.ClrType.GetCustomAttribute<System.ComponentModel.DataAnnotations.Schema.TableAttribute>(inherit: true);
        entityType.TableName = entityType.ConfiguredTableName
            ?? tableAttribute?.Name
            ?? NameRewriter.Rewrite(entityType.SetName ?? StripGenericArity(entityType.ClrType.Name), convention);
        entityType.Schema = entityType.ConfiguredSchema ?? tableAttribute?.Schema ?? _model.DefaultSchema;

        entityType.ColumnPropertyList.Clear();
        if (entityType.PrimaryKeyInternal is { } key)
        {
            entityType.ColumnPropertyList.AddRange(key.PropertyList);
        }

        Flatten(entityType, entityType.ColumnPropertyList);

        foreach (var property in entityType.ColumnPropertyList)
        {
            var defaultName = string.Join('_', property.ComplexPath.Select(c => c.Name).Append(property.Name));
            property.ColumnName = property.ConfiguredColumnName
                                  ?? (property.IsRowVersion && _provider.RowVersionColumnName is { } rowVersionColumn
                                      ? rowVersionColumn
                                      : NameRewriter.Rewrite(defaultName, convention));
        }

        var tokens = entityType.ColumnPropertyList.Where(p => p.IsConcurrencyToken).ToList();
        if (tokens.Count > 1)
        {
            _errors.Add($"The entity type '{entityType.DisplayName}' has several concurrency tokens ({string.Join(", ", tokens.Select(t => t.Name))}). EF Micro supports one token per entity type.");
        }

        entityType.ConcurrencyToken = tokens.FirstOrDefault();
    }

    private static void Flatten(TypeBase type, List<Property> columns)
    {
        foreach (var member in type.Members)
        {
            if (member.Kind == MemberKind.Scalar && type.FindPropertyInternal(member.Name) is { } property && !columns.Contains(property))
            {
                columns.Add(property);
            }
            else if (member.Kind == MemberKind.Complex && type.ComplexPropertyList.Find(c => c.Name == member.Name) is { } complex)
            {
                Flatten(complex.ComplexTypeInternal, columns);
            }
        }
    }

    // ---------------------------------------------------------------- constructors

    private void BindConstructors(TypeBase type)
    {
        foreach (var complex in type.ComplexPropertyList)
        {
            BindConstructors(complex.ComplexTypeInternal);
        }

        if (type.ClrType.IsAbstract)
        {
            // M-12: an abstract class (or an interface) cannot be instantiated, so no row could be read.
            _errors.Add(type is EntityType
                ? $"The entity type '{type.DisplayName}' is abstract, so EF Micro cannot create its instances when it reads rows. EF Micro does not map inheritance hierarchies (TPH/TPT/TPC are out of scope): map a concrete class."
                : $"The complex type '{type.DisplayName}' is abstract, so EF Micro cannot create its instances when it reads rows. Declare the complex property with a concrete type.");
            return;
        }

        var unsettable = type.PropertyList.Where(p => !p.AccessorSource.CanSet).Select(p => p.Name)
            .Concat(type.ComplexPropertyList.Where(c => !c.AccessorSource.CanSet).Select(c => c.Name))
            .ToHashSet(StringComparer.Ordinal);

        if (type.Generated?.Constructors is { } generated)
        {
            BindGeneratedConstructor(type, generated, unsettable);
            return;
        }

        (ConstructorInfo Constructor, List<ParameterBinding> Bindings)? best = null;
        foreach (var constructor in type.ClrType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            var bindings = new List<ParameterBinding>();
            foreach (var parameter in constructor.GetParameters())
            {
                if (parameter.Name is null || BindParameter(type, parameter.Name, parameter.ParameterType) is not { } binding)
                {
                    bindings = null;
                    break;
                }

                bindings.Add(binding);
            }

            if (bindings is null || !unsettable.All(name => bindings.Any(b => b.MemberName == name)))
            {
                continue;
            }

            if (best is null
                || bindings.Count < best.Value.Bindings.Count
                || (bindings.Count == best.Value.Bindings.Count && constructor.IsPublic && !best.Value.Constructor.IsPublic))
            {
                best = (constructor, bindings);
            }
        }

        if (best is { } chosen)
        {
            type.ConstructorBinding = new ConstructorBinding(chosen.Constructor, chosen.Bindings, ReflectionFactories.ForConstructor(chosen.Constructor));
            return;
        }

        if (type.ClrType.IsValueType && unsettable.Count == 0)
        {
            type.ConstructorBinding = new ConstructorBinding(null, [], ReflectionFactories.ForStructDefault(type.ClrType));
            return;
        }

        ReportNoConstructor(type, unsettable);
    }

    /// <summary>Chooses among generated constructors with the same rules as for reflected ones (MAP-5), without reflection.</summary>
    private void BindGeneratedConstructor(TypeBase type, IReadOnlyList<Internal.GeneratedConstructor> candidates, HashSet<string> unsettable)
    {
        (Internal.GeneratedConstructor Constructor, List<ParameterBinding> Bindings)? best = null;
        Internal.GeneratedConstructor? structDefault = null;
        foreach (var constructor in candidates)
        {
            if (constructor.IsImplicitStructDefault)
            {
                structDefault = constructor;
                continue;
            }

            var bindings = new List<ParameterBinding>();
            for (var i = 0; i < constructor.ParameterNames.Count; i++)
            {
                if (BindParameter(type, constructor.ParameterNames[i], constructor.ParameterTypes[i]) is not { } binding)
                {
                    bindings = null;
                    break;
                }

                bindings.Add(binding);
            }

            if (bindings is null || !unsettable.All(name => bindings.Any(b => b.MemberName == name)))
            {
                continue;
            }

            if (best is null
                || bindings.Count < best.Value.Bindings.Count
                || (bindings.Count == best.Value.Bindings.Count && constructor.IsPublic && !best.Value.Constructor.IsPublic))
            {
                best = (constructor, bindings);
            }
        }

        if (best is { } chosen)
        {
            type.ConstructorBinding = new ConstructorBinding(null, chosen.Bindings, chosen.Constructor.Factory);
            return;
        }

        if (structDefault is not null && unsettable.Count == 0)
        {
            type.ConstructorBinding = new ConstructorBinding(null, [], structDefault.Factory);
            return;
        }

        ReportNoConstructor(type, unsettable);
    }

    private void ReportNoConstructor(TypeBase type, HashSet<string> unsettable)
    {
        var nullable = _nullableToNonNullable.Where(m => m.Type == type).Select(m => m.Text).Distinct().ToList();
        _errors.Add(
            $"No usable constructor was found for '{type.DisplayName}'. Add a parameterless constructor, or a constructor whose parameter names match mapped properties"
            + (unsettable.Count > 0 ? $"; these properties have no setter or backing field and must be bound to constructor parameters: {string.Join(", ", unsettable)}." : ".")
            + (nullable.Count > 0 ? $" These constructor parameters cannot be bound because the property is nullable but the parameter is not, so a NULL value could not be passed (M-11): {string.Join("; ", nullable)}. Make the parameter nullable." : string.Empty));
    }

    /// <summary>Constructor parameters rejected only because they cannot receive the NULL of a nullable property (M-11).</summary>
    private readonly List<(TypeBase Type, string Text)> _nullableToNonNullable = [];

    private ParameterBinding? BindParameter(TypeBase type, string name, Type? parameterType)
    {
        var property = type.PropertyList.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (property is not null && (parameterType is null || Compatible(type, name, parameterType, property.ClrType, property.Name)))
        {
            return new ParameterBinding(name, parameterType ?? property.ClrType, property, null);
        }

        var complex = type.ComplexPropertyList.Find(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        if (complex is not null && (parameterType is null || Compatible(type, name, parameterType, complex.ClrType, complex.Name)))
        {
            return new ParameterBinding(name, parameterType ?? complex.ClrType, null, complex);
        }

        return null;
    }

    /// <summary>
    /// Whether a constructor parameter can receive the member's values. M-11: a non-nullable value type parameter
    /// (<c>int</c>) cannot receive the NULL of a nullable member (<c>int?</c>), as in EF Core; such a constructor is not
    /// usable and the reason is reported if no other constructor is.
    /// </summary>
    private bool Compatible(TypeBase type, string parameterName, Type parameterType, Type memberType, string memberName)
    {
        if (parameterType.IsValueType && Nullable.GetUnderlyingType(parameterType) is null && Nullable.GetUnderlyingType(memberType) is { } underlying)
        {
            if (underlying == parameterType)
            {
                _nullableToNonNullable.Add((type, $"'{parameterName}' ({TypeName(parameterType)}) for '{type.DisplayName}.{memberName}' ({TypeName(memberType)})"));
            }

            return false;
        }

        return parameterType.IsAssignableFrom(memberType) || Unwrap(parameterType) == Unwrap(memberType);
    }

    // ---------------------------------------------------------------- filters

    private void ValidateFilters()
    {
        foreach (var entityType in _model.EntityTypeList)
        {
            foreach (var filter in entityType.QueryFilterList)
            {
                ValidateFilter(entityType, filter);
            }
        }
    }

    /// <summary>Checks and binds one query filter (a separate method, so a model without filters doesn't JIT-compile it, PRD §9).</summary>
    private void ValidateFilter(EntityType entityType, QueryFilter filter)
    {
        if (filter.Filter.Parameters.Count != 1
            || !filter.Filter.Parameters[0].Type.IsAssignableFrom(entityType.ClrType)
            || filter.Filter.ReturnType != typeof(bool))
        {
            _errors.Add($"The query filter '{filter.Name ?? "(unnamed)"}' on '{entityType.DisplayName}' must be a lambda from '{entityType.DisplayName}' to bool.");
            return;
        }

        // FLT-5 (W-13): UPDATE/DELETE by key cannot join, so a write-applied filter reaching another entity is a
        // model error rather than a failure at the first write.
        if (filter.ApplyToWrites && WriteFilterNavigationFinder.Find(entityType, filter.Filter) is { } navigation)
        {
            _errors.Add(
                $"The query filter '{filter.Name ?? "(unnamed)"}' on '{entityType.DisplayName}' is applied to writes (applyToWrites: true) but uses the navigation '{navigation}' (FLT-5). "
                + "Write-applied filters can use only the entity's own columns, context members and captured values. Filter on the foreign key property instead, or remove applyToWrites.");
        }

        if (_buildingContext is null)
        {
            return;
        }

        // FLT-3: every reference to the context that built the model becomes that context's constant, which
        // the query pipeline replaces with the executing context (closure.db, config.db, a helper's parameter).
        filter.Filter = Query.Translation.FilterContextBinder.Bind(filter.Filter, _buildingContext, out var unbindable, out var hint, out var captured, out var shared);
        if (unbindable is not null)
        {
            _errors.Add(
                $"The query filter '{filter.Name ?? "(unnamed)"}' on '{entityType.DisplayName}' reaches the context instance that built the model through '{Query.ExpressionPrinter.Print(unbindable, 200, hideValues: true)}', "
                + "which cannot be rebound to the executing context: every context instance would use the first instance's values (FLT-3). "
                + (hint ?? "Reference the context itself in the filter lambda (this, a context variable or a configuration constructor parameter, e.g. 'e => e.TenantId == db.TenantId'), "
                   + "not through a method, property getter or delegate of another object that holds it."));
        }
        else if (captured is not null)
        {
            var value = Query.Translation.FilterContextBinder.Describe(captured);
            _errors.Add(
                $"The query filter '{filter.Name ?? "(unnamed)"}' on '{entityType.DisplayName}' uses the captured value '{value}', which it does not read through the context. "
                + "The model is built once, so every context instance would use what the first one captured, for example the first request's tenant (FLT-3). "
                + "Read it through a field or property of the context ('e => e.TenantId == _tenant.Id' in the context, 'e => e.TenantId == db.TenantId' in a configuration class that receives the context). "
                + $"A value that is the same for every context can be a constant or a static member, or be allowed with MicroFilter.Shared({value}).");
        }
        else
        {
            foreach (var value in shared)
            {
                _buildingContext.Options.Logger.SharedFilterValueWarning(filter.Name ?? "(unnamed)", entityType.DisplayName, Query.Translation.FilterContextBinder.Describe(value));
            }
        }
    }

    /// <summary>Finds a navigation read from the filtered entity (e.g. <c>e =&gt; e.Owner.IsActive</c>).</summary>
    private sealed class WriteFilterNavigationFinder(EntityType entityType, System.Linq.Expressions.ParameterExpression entity) : System.Linq.Expressions.ExpressionVisitor
    {
        private string? _found;

        public static string? Find(EntityType entityType, System.Linq.Expressions.LambdaExpression filter)
        {
            var finder = new WriteFilterNavigationFinder(entityType, filter.Parameters[0]);
            finder.Visit(filter.Body);
            return finder._found;
        }

        protected override System.Linq.Expressions.Expression VisitMember(System.Linq.Expressions.MemberExpression node)
        {
            if (_found is null
                && StripConvert(node.Expression) == entity
                && entityType.FindNavigation(node.Member.Name) is { } navigation)
            {
                _found = navigation.Name;
            }

            return base.VisitMember(node);
        }

        private static System.Linq.Expressions.Expression? StripConvert(System.Linq.Expressions.Expression? expression)
        {
            while (expression is System.Linq.Expressions.UnaryExpression { NodeType: System.Linq.Expressions.ExpressionType.Convert or System.Linq.Expressions.ExpressionType.TypeAs } unary)
            {
                expression = unary.Operand;
            }

            return expression;
        }
    }

    // ---------------------------------------------------------------- helpers

    internal static Type Unwrap(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static IReadOnlyList<string> SplitNames(string names)
        => names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string StripGenericArity(string name)
    {
        var index = name.IndexOf('`', StringComparison.Ordinal);
        return index < 0 ? name : name[..index];
    }

    internal static string TypeName(Type type)
        => Nullable.GetUnderlyingType(type) is { } underlying
            ? underlying.Name + "?"
            : type.IsGenericType
                ? StripGenericArity(type.Name) + "<" + string.Join(", ", type.GetGenericArguments().Select(TypeName)) + ">"
                : type.Name;
}
