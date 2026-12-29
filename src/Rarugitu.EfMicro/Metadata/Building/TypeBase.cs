using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Internal;

namespace Rarugitu.EfMicro.Metadata.Building;

/// <summary>Shared implementation of entity and complex types.</summary>
internal abstract class TypeBase : ITypeBase
{
    private readonly List<MemberEntry> _members = [];
    private readonly Dictionary<string, MemberEntry> _membersByName = new(StringComparer.Ordinal);

    protected TypeBase(Model model, [DynamicallyAccessedMembers(DynamicTypes.Entity)] Type clrType)
    {
        Model = model;
        ClrType = clrType;
        Generated = GeneratedCodeRegistry.FindEntity(clrType);
        DiscoverMembers();
    }

    public Model Model { get; }

    [DynamicallyAccessedMembers(DynamicTypes.Entity)]
    public Type ClrType { get; }

    public GeneratedEntityInfo? Generated { get; }

    public abstract string DisplayName { get; }

    public abstract IEntityType ContainingEntityType { get; }

    public IReadOnlyList<MemberEntry> Members => _members;

    public List<Property> PropertyList { get; } = [];

    public List<ComplexProperty> ComplexPropertyList { get; } = [];

    public IReadOnlyList<IProperty> Properties => PropertyList;

    public IReadOnlyList<IComplexProperty> ComplexProperties => ComplexPropertyList;

    public ConstructorBinding ConstructorBinding { get; set; } = null!;

    public IProperty? FindProperty(string name) => FindPropertyInternal(name);

    public IComplexProperty? FindComplexProperty(string name) => ComplexPropertyList.Find(p => p.Name == name);

    public Property? FindPropertyInternal(string name) => PropertyList.Find(p => p.Name == name);

    public MemberEntry? FindMember(string name) => _membersByName.GetValueOrDefault(name);

    public MemberEntry GetMember(string name)
        => FindMember(name)
           ?? throw new InvalidOperationException(
               $"EF Micro: '{name}' is not a public instance property of '{ClrType.Name}'. Only properties with a getter can be mapped.");

    /// <summary>Gets or creates the scalar property for a member (Fluent API path).</summary>
    public Property GetOrCreateProperty(string name, bool explicitKind = true)
    {
        Model.EnsureMutable();
        var member = GetMember(name);
        if (member.Kind is MemberKind.Complex or MemberKind.Navigation && member.IsKindExplicit && explicitKind)
        {
            throw new InvalidOperationException($"EF Micro: '{ClrType.Name}.{name}' is already configured as a {member.Kind.ToString().ToLowerInvariant()} property.");
        }

        var existing = FindPropertyInternal(name);
        if (existing is not null)
        {
            return existing;
        }

        member.Kind = MemberKind.Scalar;
        member.IsKindExplicit |= explicitKind;
        var property = new Property(this, member);
        PropertyList.Add(property);
        return property;
    }

    /// <summary>Gets or creates the complex property for a member.</summary>
    public ComplexProperty GetOrCreateComplexProperty(string name, [DynamicallyAccessedMembers(DynamicTypes.Entity)] Type complexClrType, bool explicitKind = true)
    {
        Model.EnsureMutable();
        var member = GetMember(name);
        var existing = ComplexPropertyList.Find(p => p.Name == name);
        if (existing is not null)
        {
            return existing;
        }

        member.Kind = MemberKind.Complex;
        member.IsKindExplicit |= explicitKind;
        var complexProperty = new ComplexProperty(this, member, complexClrType);
        ComplexPropertyList.Add(complexProperty);
        return complexProperty;
    }

    public void Ignore(string name)
    {
        Model.EnsureMutable();
        var member = GetMember(name);
        member.Kind = MemberKind.Ignored;
        member.IsKindExplicit = true;
        PropertyList.RemoveAll(p => p.Name == name);
        ComplexPropertyList.RemoveAll(p => p.Name == name);
    }

    public PropertyAccessor CreateAccessor(MemberEntry member)
        => (PropertyAccessor?)Generated?.FindAccessor(member.Name) ?? new ReflectionPropertyAccessor(member.Property, member.Field, member.Setter);

    private void DiscoverMembers()
    {
        foreach (var reflected in ClrType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (reflected.GetIndexParameters().Length > 0 || reflected.GetGetMethod(nonPublic: true) is null || _membersByName.ContainsKey(reflected.Name))
            {
                continue;
            }

            // M-4: a property inherited from a base class, reflected through the derived type, hides its private
            // accessors (a 'private set' on EntityBase<TKey>.Id). Use the declaration as its declaring type sees it.
            var property = Declared(reflected);
            var setter = FindSetter(property);
            var field = setter is null ? FindBackingField(property) : null;
            var member = new MemberEntry(property.Name, property.PropertyType, property, field, setter)
            {
                MayHaveAttributes = Generated?.FindMember(property.Name) is not { MayHaveAttributes: false },
            };
            if (member.HasAttribute<System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute>())
            {
                member.Kind = MemberKind.Ignored;
            }

            _members.Add(member);
            _membersByName.Add(member.Name, member);
        }
    }

    /// <summary>The declaration of <paramref name="property"/> reflected from its declaring type.</summary>
    private static PropertyInfo Declared(PropertyInfo property)
    {
        if (property.DeclaringType is not { } declaring || property.ReflectedType == declaring)
        {
            return property;
        }

        foreach (var candidate in AssumeMembersKept(declaring).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            if (candidate.Name == property.Name && candidate.GetIndexParameters().Length == 0)
            {
                return candidate;
            }
        }

        return property;
    }

    /// <summary>
    /// The property's setter or init accessor; for an override that redeclares only the getter, the setter of the
    /// overridden declaration (like the generator, which follows <c>OverriddenProperty</c>).
    /// </summary>
    private static MethodInfo? FindSetter(PropertyInfo property)
    {
        if (property.GetSetMethod(nonPublic: true) is { } own)
        {
            return own;
        }

        // Only an override inherits the setter of the declaration it overrides ('new' hides it instead).
        var getter = property.GetGetMethod(nonPublic: true);
        var root = getter?.GetBaseDefinition();
        if (getter is null || root is null || root.DeclaringType == getter.DeclaringType)
        {
            return null;
        }

        for (var type = property.DeclaringType?.BaseType; type is not null && type != typeof(object); type = type.BaseType)
        {
            foreach (var candidate in AssumeMembersKept(type).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (candidate.Name != property.Name
                    || candidate.GetIndexParameters().Length > 0
                    || candidate.GetGetMethod(nonPublic: true)?.GetBaseDefinition() is not { } candidateRoot
                    || !candidateRoot.HasSameMetadataDefinitionAs(root))
                {
                    continue;
                }

                if (candidate.GetSetMethod(nonPublic: true) is { } inherited)
                {
                    return inherited;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The field set for a property without a setter: the compiler-generated backing field of an auto-property (on the
    /// property's declaring type, which may be a base class), then <c>_camel</c>, <c>_Name</c>, <c>m_camel</c> (on the
    /// type, or a non-private field of a base type) with the property's type or a more specific one. The generator finds the
    /// same field, and leaves one of a more specific type to reflection.
    /// </summary>
    private FieldInfo? FindBackingField(PropertyInfo property)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var propertyName = property.Name;
        if (property.DeclaringType is { } declaring
            && AssumeMembersKept(declaring).GetField($"<{propertyName}>k__BackingField", flags | BindingFlags.DeclaredOnly) is { } backing)
        {
            return backing;
        }

        // A conventional field must hold a value of the property's type (M-3: '_tags' is not the field of
        // 'int Tags => _tags.Count'), as in EF Core; a more specific field type is allowed, as for the read-only
        // wrapper 'IReadOnlyCollection<Kid> Kids => _kids.AsReadOnly()' over 'List<Kid> _kids' (M-2).
        var camel = char.ToLowerInvariant(propertyName[0]) + propertyName[1..];
        foreach (var name in (ReadOnlySpan<string>)["_" + camel, "_" + propertyName, "m_" + camel])
        {
            if (ClrType.GetField(name, flags) is { } field && property.PropertyType.IsAssignableFrom(field.FieldType))
            {
                return field;
            }
        }

        return null;
    }

    /// <summary>
    /// Base classes of a mapped type (and its own declaring types) are reflected only by the reflection fallback; their
    /// mapped members are the ones the derived type's annotation keeps, and the generator replaces this under NativeAOT.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2068", Justification = "Reflection fallback only: see TypeDiscovery's remarks.")]
    [return: DynamicallyAccessedMembers(DynamicTypes.Entity)]
    private static Type AssumeMembersKept(Type type) => type;

    public override string ToString() => DisplayName;
}

/// <summary>An entity type.</summary>
internal sealed class EntityType : TypeBase, IEntityType
{
    public EntityType(Model model, [DynamicallyAccessedMembers(DynamicTypes.Entity)] Type clrType)
        : base(model, clrType)
    {
    }

    public override string DisplayName => ClrType.Name;

    public override IEntityType ContainingEntityType => this;

    // ----- configuration -----
    public string? SetName { get; set; }

    /// <summary>Whether the Fluent API configured the type (<c>Entity&lt;T&gt;()</c>), which wins over a class-level <c>[NotMapped]</c>.</summary>
    public bool IsConfiguredExplicitly { get; set; }

    public string? ConfiguredTableName { get; set; }

    public string? ConfiguredSchema { get; set; }

    public bool ConfiguredIsView { get; set; }

    public bool? ConfiguredIsKeyless { get; set; }

    public IReadOnlyList<string>? ConfiguredKey { get; set; }

    public List<QueryFilter> QueryFilterList { get; } = [];

    public List<string> TriggerList { get; } = [];

    // ----- finalized -----
    public string TableName { get; set; } = "";

    public string? Schema { get; set; }

    public bool IsView => ConfiguredIsView;

    public Key? PrimaryKeyInternal { get; set; }

    public IKey? PrimaryKey => PrimaryKeyInternal;

    public bool IsKeyless => PrimaryKeyInternal is null;

    public List<Property> ColumnPropertyList { get; } = [];

    public IReadOnlyList<IProperty> ColumnProperties => ColumnPropertyList;

    public List<Navigation> NavigationList { get; } = [];

    public IReadOnlyList<INavigation> Navigations => NavigationList;

    public List<ForeignKey> ForeignKeyList { get; } = [];

    public IReadOnlyList<IForeignKey> ForeignKeys => ForeignKeyList;

    public List<ForeignKey> ReferencingForeignKeyList { get; } = [];

    public IReadOnlyList<IForeignKey> ReferencingForeignKeys => ReferencingForeignKeyList;

    public IReadOnlyList<IQueryFilter> QueryFilters => QueryFilterList;

    public IReadOnlyList<string> Triggers => TriggerList;

    public IProperty? ConcurrencyToken { get; set; }

    public INavigation? FindNavigation(string name) => NavigationList.Find(n => n.Name == name);

    public void SetQueryFilter(string? name, System.Linq.Expressions.LambdaExpression? filter, bool applyToWrites)
    {
        Model.EnsureMutable();
        QueryFilterList.RemoveAll(f => f.Name == name);
        if (filter is not null)
        {
            QueryFilterList.Add(new QueryFilter(this, name, filter, applyToWrites));
        }
    }
}

/// <summary>A complex type, owned by a <see cref="ComplexProperty"/>.</summary>
internal sealed class ComplexType : TypeBase, IComplexType
{
    public ComplexType(Model model, ComplexProperty owner, [DynamicallyAccessedMembers(DynamicTypes.Entity)] Type clrType)
        : base(model, clrType)
    {
        Owner = owner;
    }

    public ComplexProperty Owner { get; }

    public IComplexProperty ComplexProperty => Owner;

    public override string DisplayName => $"{Owner.DeclaringTypeBase.DisplayName}.{Owner.Name}#{ClrType.Name}";

    public override IEntityType ContainingEntityType => Owner.DeclaringTypeBase.ContainingEntityType;
}
