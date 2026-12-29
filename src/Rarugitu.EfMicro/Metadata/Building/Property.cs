using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Metadata.Building;

/// <summary>A scalar property. Configuration is applied in order: conventions &lt; attributes &lt; Fluent API.</summary>
internal sealed class Property : IProperty
{
    public Property(TypeBase declaringType, MemberEntry member)
    {
        DeclaringTypeBase = declaringType;
        Member = member;
        ApplyAttributes();
    }

    public TypeBase DeclaringTypeBase { get; }

    public MemberEntry Member { get; }

    public string Name => Member.Name;

    public Type ClrType => Member.ClrType;

    public ITypeBase DeclaringType => DeclaringTypeBase;

    public IEntityType DeclaringEntityType => DeclaringTypeBase.ContainingEntityType;

    public PropertyInfo? PropertyInfo => Member.Property;

    public FieldInfo? FieldInfo => Member.Field;

    public string DisplayName => $"{DeclaringTypeBase.DisplayName}.{Name}";

    // ----- configuration (null = not configured) -----
    public string? ConfiguredColumnName { get; set; }

    public string? ConfiguredColumnType { get; set; }

    public bool? ConfiguredIsNullable { get; set; }

    public int? ConfiguredMaxLength { get; set; }

    public int? ConfiguredPrecision { get; set; }

    public int? ConfiguredScale { get; set; }

    public bool? ConfiguredIsUnicode { get; set; }

    public ValueGenerated? ConfiguredValueGenerated { get; set; }

    public bool ConfiguredIsConcurrencyToken { get; set; }

    public bool ConfiguredIsRowVersion { get; set; }

    public ValueConverter? ConfiguredConverter { get; set; }

    /// <summary>Whether <see cref="ConfiguredConverter"/> was configured; if so, <see langword="null"/> means no conversion, not even a model-wide one.</summary>
    public bool IsConversionConfigured { get; set; }

    public string? ConversionError { get; set; }

    // ----- finalized -----
    public IReadOnlyList<IComplexProperty> ComplexPath { get; set; } = [];

    public bool IsNullable { get; set; }

    public string ColumnName { get; set; } = "";

    public string? ColumnType => ConfiguredColumnType;

    public int? MaxLength { get; set; }

    public int? Precision { get; set; }

    public int? Scale { get; set; }

    public bool? IsUnicode { get; set; }

    public ValueGenerated ValueGenerated { get; set; }

    public bool IsClientGenerated { get; set; }

    public bool IsConcurrencyToken => ConcurrencyTokenKind != ConcurrencyTokenKind.None;

    public bool IsRowVersion => ConfiguredIsRowVersion;

    public ConcurrencyTokenKind ConcurrencyTokenKind { get; set; }

    public bool IsPrimaryKey { get; set; }

    public bool IsForeignKey { get; set; }

    public ValueConverter? ValueConverter { get; set; }

    public TypeMapping TypeMapping { get; set; } = null!;

    public LazyAccessor AccessorSource { get; set; } = null!;

    public PropertyAccessor Accessor => field ??= AccessorSource.Accessor;

    private void ApplyAttributes()
    {
        if (Member.GetAttribute<ColumnAttribute>() is { } column)
        {
            ConfiguredColumnName = column.Name;
            ConfiguredColumnType = column.TypeName;
        }

        if (Member.GetAttribute<MaxLengthAttribute>() is { Length: > 0 } maxLength)
        {
            ConfiguredMaxLength = maxLength.Length;
        }

        if (Member.GetAttribute<StringLengthAttribute>() is { } stringLength)
        {
            ConfiguredMaxLength = stringLength.MaximumLength;
        }

        if (Member.HasAttribute<RequiredAttribute>())
        {
            ConfiguredIsNullable = false;
        }

        if (Member.HasAttribute<TimestampAttribute>())
        {
            ConfiguredIsRowVersion = true;
        }

        if (Member.HasAttribute<ConcurrencyCheckAttribute>())
        {
            ConfiguredIsConcurrencyToken = true;
        }

        if (Member.GetAttribute<DatabaseGeneratedAttribute>() is { } generated)
        {
            ConfiguredValueGenerated = generated.DatabaseGeneratedOption switch
            {
                DatabaseGeneratedOption.Identity => ValueGenerated.OnAdd,
                DatabaseGeneratedOption.Computed => ValueGenerated.OnAddOrUpdate,
                _ => ValueGenerated.Never,
            };
        }

        if (Member.GetAttribute<PrecisionAttribute>() is { } precision)
        {
            ConfiguredPrecision = precision.Precision;
            ConfiguredScale = precision.Scale;
        }

        if (Member.GetAttribute<UnicodeAttribute>() is { } unicode)
        {
            ConfiguredIsUnicode = unicode.IsUnicode;
        }
    }

    /// <summary>Reads this property's value from an entity instance, walking <see cref="ComplexPath"/>.</summary>
    public object? GetValueFromEntity(object entity)
    {
        var current = entity;
        foreach (var complex in ComplexPath)
        {
            current = complex.Accessor.GetValue(current);
            if (current is null)
            {
                return null;
            }
        }

        return Accessor.GetValue(current);
    }

    public override string ToString() => DisplayName;
}

/// <summary>A property holding a complex type (VAL-1, VAL-2).</summary>
internal sealed class ComplexProperty : IComplexProperty
{
    public ComplexProperty(TypeBase declaringType, MemberEntry member, [DynamicallyAccessedMembers(DynamicTypes.Entity)] Type complexClrType)
    {
        DeclaringTypeBase = declaringType;
        Member = member;
        ComplexTypeInternal = new ComplexType(declaringType.Model, this, complexClrType);
        if (member.HasAttribute<RequiredAttribute>())
        {
            ConfiguredIsRequired = true;
        }
    }

    public TypeBase DeclaringTypeBase { get; }

    public MemberEntry Member { get; }

    public ComplexType ComplexTypeInternal { get; }

    public string Name => Member.Name;

    public Type ClrType => Member.ClrType;

    public ITypeBase DeclaringType => DeclaringTypeBase;

    public IComplexType ComplexType => ComplexTypeInternal;

    public bool? ConfiguredIsRequired { get; set; }

    public bool IsNullable { get; set; }

    public PropertyInfo? PropertyInfo => Member.Property;

    public FieldInfo? FieldInfo => Member.Field;

    public LazyAccessor AccessorSource { get; set; } = null!;

    public PropertyAccessor Accessor => field ??= AccessorSource.Accessor;

    public override string ToString() => $"{DeclaringTypeBase.DisplayName}.{Name}";
}

internal sealed class Key(EntityType declaringEntityType, IReadOnlyList<Property> properties) : IKey
{
    public IReadOnlyList<Property> PropertyList { get; } = properties;

    public IReadOnlyList<IProperty> Properties => PropertyList;

    public IEntityType DeclaringEntityType { get; } = declaringEntityType;

    public override string ToString() => $"{DeclaringEntityType.DisplayName}({string.Join(", ", PropertyList.Select(p => p.Name))})";
}

internal sealed class ForeignKey : IForeignKey
{
    public required IReadOnlyList<Property> PropertyList { get; init; }

    public required Key PrincipalKeyInternal { get; init; }

    public required EntityType Dependent { get; init; }

    public required EntityType Principal { get; init; }

    public IReadOnlyList<IProperty> Properties => PropertyList;

    public IKey PrincipalKey => PrincipalKeyInternal;

    public IEntityType DeclaringEntityType => Dependent;

    public IEntityType PrincipalEntityType => Principal;

    public Navigation? DependentToPrincipalInternal { get; set; }

    public Navigation? PrincipalToDependentInternal { get; set; }

    public INavigation? DependentToPrincipal => DependentToPrincipalInternal;

    public INavigation? PrincipalToDependent => PrincipalToDependentInternal;

    public bool IsRequired { get; set; }

    public bool IsUnique { get; set; }

    public override string ToString()
        => $"{Dependent.DisplayName}({string.Join(", ", PropertyList.Select(p => p.Name))}) -> {Principal.DisplayName}";
}

internal sealed class Navigation(MemberEntry member, EntityType declaringEntityType, EntityType targetEntityType, bool isCollection, ForeignKey foreignKey, bool isOnDependent, LazyAccessor accessor)
    : INavigation
{
    public MemberEntry Member { get; } = member;

    public string Name => Member.Name;

    public Type ClrType => Member.ClrType;

    public IEntityType DeclaringEntityType { get; } = declaringEntityType;

    public IEntityType TargetEntityType { get; } = targetEntityType;

    public bool IsCollection { get; } = isCollection;

    public IForeignKey ForeignKey { get; } = foreignKey;

    public bool IsOnDependent { get; } = isOnDependent;

    public INavigation? Inverse => IsOnDependent ? ((ForeignKey)ForeignKey).PrincipalToDependentInternal : ((ForeignKey)ForeignKey).DependentToPrincipalInternal;

    public PropertyInfo? PropertyInfo => Member.Property;

    public FieldInfo? FieldInfo => Member.Field;

    public PropertyAccessor Accessor => field ??= accessor.Accessor;

    public override string ToString() => $"{DeclaringEntityType.DisplayName}.{Name}";
}

internal sealed class QueryFilter(EntityType entityType, string? name, System.Linq.Expressions.LambdaExpression filter, bool applyToWrites) : IQueryFilter
{
    public string? Name { get; } = name;

    /// <summary>The filter lambda; rewritten at model finalization so references to the building context are rebindable (FLT-3).</summary>
    public System.Linq.Expressions.LambdaExpression Filter { get; set; } = filter;

    public bool ApplyToWrites { get; } = applyToWrites;

    public IEntityType EntityType { get; } = entityType;
}
