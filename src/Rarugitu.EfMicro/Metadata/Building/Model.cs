using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Metadata.Building;

/// <summary>The model: mutable while <see cref="ModelBuilder"/> runs, read-only after finalization.</summary>
internal sealed class Model : IModel
{
    private readonly List<EntityType> _entityTypes = [];
    private readonly Dictionary<Type, EntityType> _byType = [];

    public Model(TypeMappingSource typeMappingSource, string contextName)
    {
        TypeMappingSource = typeMappingSource;
        ContextName = contextName;
    }

    public TypeMappingSource TypeMappingSource { get; }

    public string ContextName { get; }

    public NamingConvention NamingConvention { get; set; }

    public string? DefaultSchema { get; set; }

    public bool IsReadOnly { get; private set; }

    public ModelConfiguration Configuration { get; } = new();

    public HashSet<Type> IgnoredTypes { get; } = [];

    public List<RelationshipConfiguration> Relationships { get; } = [];

    public IReadOnlyList<EntityType> EntityTypeList => _entityTypes;

    public IReadOnlyList<IEntityType> EntityTypes => _entityTypes;

    public EntityType GetOrAddEntityType([DynamicallyAccessedMembers(DynamicTypes.Entity)] Type clrType, string? setName = null)
    {
        EnsureMutable();
        if (_byType.TryGetValue(clrType, out var existing))
        {
            existing.SetName ??= setName;
            return existing;
        }

        if (IgnoredTypes.Contains(clrType))
        {
            throw new InvalidOperationException($"EF Micro: the type '{clrType.Name}' was ignored with Ignore<{clrType.Name}>() and cannot be used as an entity type.");
        }

        var entityType = new EntityType(this, clrType) { SetName = setName };
        _byType.Add(clrType, entityType);
        _entityTypes.Add(entityType);
        return entityType;
    }

    public void RemoveEntityType(Type clrType)
    {
        EnsureMutable();
        if (_byType.Remove(clrType, out var entityType))
        {
            _entityTypes.Remove(entityType);
        }
    }

    public EntityType? FindEntityTypeInternal(Type clrType) => _byType.GetValueOrDefault(clrType);

    public IEntityType? FindEntityType(Type clrType) => _byType.GetValueOrDefault(clrType);

    public IEntityType GetEntityType(Type clrType)
        => FindEntityType(clrType)
           ?? throw new InvalidOperationException(
               $"EF Micro: the type '{clrType.Name}' is not an entity type in the model of '{ContextName}'. "
               + $"Add a MicroSet<{clrType.Name}> property to the context or call modelBuilder.Entity<{clrType.Name}>() in OnModelCreating.");

    /// <summary>
    /// The configuration for the relationship of <paramref name="added"/>'s navigations. Configuring a relationship again, from
    /// either end, continues the first configuration, so that a later call wins (MAP-3).
    /// </summary>
    public RelationshipConfiguration ConfigureRelationship(RelationshipConfiguration added)
    {
        var existing = Relationships.FindAll(r => r.IsSameRelationship(added, out _));
        if (existing.Count == 0)
        {
            Relationships.Add(added);
            return added;
        }

        var result = existing[0];
        result.Update(added);
        foreach (var other in existing.Skip(1))
        {
            // The new call names both navigations of what were two configurations so far.
            result.TakeDefaults(other);
            Relationships.Remove(other);
        }

        return result;
    }

    public void EnsureMutable()
    {
        if (IsReadOnly)
        {
            throw new InvalidOperationException("EF Micro: the model is read-only after it has been built.");
        }
    }

    public void Freeze() => IsReadOnly = true;
}

/// <summary>Model-wide configuration from <c>ConfigureConventions</c> (VAL-3).</summary>
internal sealed class ModelConfiguration
{
    public Dictionary<Type, PropertyTypeConfiguration> PropertyTypes { get; } = [];

    public HashSet<Type> ComplexTypes { get; } = [];

    public PropertyTypeConfiguration? Find(Type clrType)
        => PropertyTypes.GetValueOrDefault(Nullable.GetUnderlyingType(clrType) ?? clrType);

    public PropertyTypeConfiguration GetOrAdd(Type clrType)
    {
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (!PropertyTypes.TryGetValue(type, out var configuration))
        {
            configuration = new PropertyTypeConfiguration();
            PropertyTypes.Add(type, configuration);
        }

        return configuration;
    }
}

/// <summary>Facets applied to every property of a CLR type.</summary>
internal sealed class PropertyTypeConfiguration
{
    public ValueConverter? Converter { get; set; }

    public string? ConversionError { get; set; }

    public string? ColumnType { get; set; }

    public int? MaxLength { get; set; }

    public int? Precision { get; set; }

    public int? Scale { get; set; }

    public bool? IsUnicode { get; set; }
}

/// <summary>A relationship configured with the Fluent API (HasOne/HasMany ... WithOne/WithMany).</summary>
internal sealed class RelationshipConfiguration
{
    public required EntityType Principal { get; set; }

    public required EntityType Dependent { get; set; }

    /// <summary>The reference navigation on the dependent pointing at the principal.</summary>
    public string? DependentToPrincipal { get; set; }

    /// <summary>The navigation on the principal (collection, or reference for one-to-one).</summary>
    public string? PrincipalToDependent { get; set; }

    public bool IsUnique { get; set; }

    /// <summary>For one-to-one: whether the dependent side has been decided (by HasForeignKey&lt;T&gt;).</summary>
    public bool IsDependentKnown { get; set; } = true;

    public IReadOnlyList<string>? ForeignKeyProperties { get; set; }

    public IReadOnlyList<string>? PrincipalKeyProperties { get; set; }

    public bool? IsRequired { get; set; }

    /// <summary>
    /// Whether both configure the same relationship: they share a navigation and no other one contradicts it.
    /// <paramref name="swapped"/>: <paramref name="other"/> names the ends the other way round.
    /// </summary>
    public bool IsSameRelationship(RelationshipConfiguration other, out bool swapped)
    {
        swapped = !HasEnds(other.Principal, other.Dependent, other.PrincipalToDependent, other.DependentToPrincipal);
        return !swapped || HasEnds(other.Dependent, other.Principal, other.DependentToPrincipal, other.PrincipalToDependent);
    }

    /// <summary>Applies a later configuration of the same relationship.</summary>
    public void Update(RelationshipConfiguration later)
    {
        IsSameRelationship(later, out var swapped);
        if (swapped && (later.IsDependentKnown || Principal == Dependent))
        {
            // The other end is the dependent now (in a self-reference only the navigations tell): the keys do not apply to it.
            SwapEnds();
            ForeignKeyProperties = null;
            PrincipalKeyProperties = null;
            swapped = false;
        }

        DependentToPrincipal ??= swapped ? later.PrincipalToDependent : later.DependentToPrincipal;
        PrincipalToDependent ??= swapped ? later.DependentToPrincipal : later.PrincipalToDependent;
        IsUnique = later.IsUnique;
        IsDependentKnown |= later.IsDependentKnown;
    }

    /// <summary>Takes from another configuration of the same relationship what this one does not configure.</summary>
    public void TakeDefaults(RelationshipConfiguration other)
    {
        IsSameRelationship(other, out var swapped);
        if (swapped && other.IsDependentKnown && !IsDependentKnown)
        {
            SwapEnds();
            swapped = false;
        }

        if (!swapped)
        {
            IsDependentKnown |= other.IsDependentKnown;
            ForeignKeyProperties ??= other.ForeignKeyProperties;
            PrincipalKeyProperties ??= other.PrincipalKeyProperties;
        }

        IsRequired ??= other.IsRequired;
    }

    private bool HasEnds(EntityType principal, EntityType dependent, string? toDependent, string? toPrincipal)
        => Principal == principal && Dependent == dependent
           && ((toDependent is not null && PrincipalToDependent == toDependent) || (toPrincipal is not null && DependentToPrincipal == toPrincipal))
           && (toDependent is null || PrincipalToDependent is null || PrincipalToDependent == toDependent)
           && (toPrincipal is null || DependentToPrincipal is null || DependentToPrincipal == toPrincipal);

    public void SwapEnds()
    {
        (Principal, Dependent) = (Dependent, Principal);
        (DependentToPrincipal, PrincipalToDependent) = (PrincipalToDependent, DependentToPrincipal);
    }
}
