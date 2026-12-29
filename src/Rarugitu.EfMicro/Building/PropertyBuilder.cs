using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Metadata.Building;
using Rarugitu.EfMicro.Metadata.Conventions;

namespace Rarugitu.EfMicro;

/// <summary>Configures a scalar property (MAP-3). Mirrors EF Core's <c>PropertyBuilder&lt;TProperty&gt;</c>.</summary>
public class PropertyBuilder<TProperty>
{
    internal PropertyBuilder(Property property)
    {
        Property = property;
        property.DeclaringTypeBase.Model.EnsureMutable();
    }

    internal Property Property { get; }

    public virtual PropertyBuilder<TProperty> HasColumnName(string? name)
    {
        Property.ConfiguredColumnName = name;
        return this;
    }

    /// <summary>
    /// Sets the store type, e.g. <c>varchar(100)</c>, <c>decimal(19,4)</c> or <c>jsonb</c> (like <c>[Column(TypeName = ...)]</c>).
    /// The name selects how values are sent (S-3): its facets (length, precision and scale) override <c>HasMaxLength</c>,
    /// <c>IsUnicode</c> and <c>HasPrecision</c>, and parameters get the matching type (SQL Server <c>varchar</c>,
    /// <c>datetime</c>, <c>money</c>, ...; PostgreSQL <c>jsonb</c>, <c>timestamp without time zone</c>, <c>date</c>, ...).
    /// A name the provider does not know keeps the CLR type's mapping; on PostgreSQL, strings are then sent untyped
    /// so the database reads them as the column's type (native enums, <c>citext</c>).
    /// </summary>
    public virtual PropertyBuilder<TProperty> HasColumnType(string? typeName)
    {
        Property.ConfiguredColumnType = typeName;
        return this;
    }

    /// <summary>
    /// Converts with a built-in converter to the provider type <typeparamref name="TConversion"/> (VAL-4), or uses the
    /// <see cref="ValueConverter"/> type <typeparamref name="TConversion"/> (VAL-3).
    /// </summary>
    public virtual PropertyBuilder<TProperty> HasConversion<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TConversion>()
    {
        Property.IsConversionConfigured = true;
        if (typeof(ValueConverter).IsAssignableFrom(typeof(TConversion)))
        {
            Property.ConfiguredConverter = (ValueConverter)Activator.CreateInstance(typeof(TConversion))!;
            Property.ConversionError = null;
            return this;
        }

        Property.ConfiguredConverter = BuiltInConverterFactory.Create<TProperty, TConversion>();
        Property.ConversionError = Property.ConfiguredConverter is null && ModelFinalizer.Unwrap(typeof(TProperty)) != ModelFinalizer.Unwrap(typeof(TConversion))
            ? $"there is no built-in conversion from '{ModelFinalizer.TypeName(typeof(TProperty))}' to '{ModelFinalizer.TypeName(typeof(TConversion))}'. Use HasConversion(convertToProvider, convertFromProvider) or a ValueConverter."
            : null;
        return this;
    }

    /// <summary>Uses <paramref name="converter"/>; <see langword="null"/> removes a configured converter, also one from <c>ConfigureConventions</c> (VAL-3).</summary>
    public virtual PropertyBuilder<TProperty> HasConversion(ValueConverter? converter)
    {
        Property.ConfiguredConverter = converter;
        Property.IsConversionConfigured = true;
        Property.ConversionError = null;
        return this;
    }

    /// <summary>Converts with two expressions (VAL-3).</summary>
    public virtual PropertyBuilder<TProperty> HasConversion<TProvider>(
        Expression<Func<TProperty, TProvider>> convertToProviderExpression,
        Expression<Func<TProvider, TProperty>> convertFromProviderExpression)
        => HasConversion(new ValueConverter<TProperty, TProvider>(convertToProviderExpression, convertFromProviderExpression));

    public virtual PropertyBuilder<TProperty> IsRequired(bool required = true)
    {
        Property.ConfiguredIsNullable = !required;
        return this;
    }

    public virtual PropertyBuilder<TProperty> HasMaxLength(int maxLength)
    {
        Property.ConfiguredMaxLength = maxLength;
        return this;
    }

    public virtual PropertyBuilder<TProperty> HasPrecision(int precision, int scale)
    {
        Property.ConfiguredPrecision = precision;
        Property.ConfiguredScale = scale;
        return this;
    }

    public virtual PropertyBuilder<TProperty> HasPrecision(int precision)
    {
        Property.ConfiguredPrecision = precision;
        return this;
    }

    public virtual PropertyBuilder<TProperty> IsUnicode(bool unicode = true)
    {
        Property.ConfiguredIsUnicode = unicode;
        return this;
    }

    /// <summary>Marks the property as a database-generated row version: SQL Server <c>rowversion</c>, PostgreSQL <c>xmin</c> (CON-1).</summary>
    public virtual PropertyBuilder<TProperty> IsRowVersion()
    {
        Property.ConfiguredIsRowVersion = true;
        return this;
    }

    /// <summary>
    /// Marks the property as a concurrency token. Allowed for int/long version counters (CON-2) and database-generated
    /// values; ordinary business columns are rejected (CON-4).
    /// </summary>
    public virtual PropertyBuilder<TProperty> IsConcurrencyToken(bool concurrencyToken = true)
    {
        Property.ConfiguredIsConcurrencyToken = concurrencyToken;
        return this;
    }

    public virtual PropertyBuilder<TProperty> ValueGeneratedOnAdd()
    {
        Property.ConfiguredValueGenerated = ValueGenerated.OnAdd;
        return this;
    }

    public virtual PropertyBuilder<TProperty> ValueGeneratedOnAddOrUpdate()
    {
        Property.ConfiguredValueGenerated = ValueGenerated.OnAddOrUpdate;
        return this;
    }

    public virtual PropertyBuilder<TProperty> ValueGeneratedNever()
    {
        Property.ConfiguredValueGenerated = ValueGenerated.Never;
        return this;
    }
}

/// <summary>Configures a complex property and its members (VAL-1, VAL-2).</summary>
public class ComplexPropertyBuilder<TComplex>
{
    internal ComplexPropertyBuilder(ComplexProperty complexProperty) => ComplexPropertyMetadata = complexProperty;

    internal ComplexProperty ComplexPropertyMetadata { get; }

    private ComplexType Type => ComplexPropertyMetadata.ComplexTypeInternal;

    /// <summary>Configures a scalar property of the complex type.</summary>
    public virtual PropertyBuilder<TProperty> Property<TProperty>(Expression<Func<TComplex, TProperty>> propertyExpression)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);
        return new PropertyBuilder<TProperty>(Type.GetOrCreateProperty(ExpressionMembers.GetMemberName(propertyExpression, nameof(propertyExpression))));
    }

    /// <summary>Configures a nested complex property.</summary>
    public virtual ComplexPropertyBuilder<TNested> ComplexProperty<[DynamicallyAccessedMembers(Infrastructure.DynamicTypes.Entity)] TNested>(Expression<Func<TComplex, TNested>> propertyExpression)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);
        var name = ExpressionMembers.GetMemberName(propertyExpression, nameof(propertyExpression));
        return new ComplexPropertyBuilder<TNested>(Type.GetOrCreateComplexProperty(name, EntityTypeBuilder<object>.ComplexClrType<TNested>()));
    }

    /// <summary>Configures a nested complex property.</summary>
    public virtual ComplexPropertyBuilder<TComplex> ComplexProperty<[DynamicallyAccessedMembers(Infrastructure.DynamicTypes.Entity)] TNested>(
        Expression<Func<TComplex, TNested>> propertyExpression,
        Action<ComplexPropertyBuilder<TNested>> buildAction)
    {
        ArgumentNullException.ThrowIfNull(buildAction);
        buildAction(ComplexProperty(propertyExpression));
        return this;
    }

    public virtual ComplexPropertyBuilder<TComplex> Ignore(Expression<Func<TComplex, object?>> propertyExpression)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);
        Type.Ignore(ExpressionMembers.GetMemberName(propertyExpression, nameof(propertyExpression)));
        return this;
    }

    public virtual ComplexPropertyBuilder<TComplex> Ignore(string propertyName)
    {
        Type.Ignore(propertyName);
        return this;
    }

    /// <summary>Whether the complex value is required; optional complex values map NULL in every column to <see langword="null"/> (VAL-2).</summary>
    public virtual ComplexPropertyBuilder<TComplex> IsRequired(bool required = true)
    {
        ComplexPropertyMetadata.ConfiguredIsRequired = required;
        return this;
    }
}
