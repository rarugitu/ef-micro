using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Rarugitu.EfMicro.Metadata.Building;

namespace Rarugitu.EfMicro;

/// <summary>Returned by <c>HasOne</c>; continue with <c>WithMany</c> or <c>WithOne</c> (REL-1).</summary>
public class ReferenceNavigationBuilder<TEntity, TRelatedEntity>
    where TEntity : class
    where TRelatedEntity : class
{
    private readonly EntityType _declaring;
    private readonly EntityType _related;
    private readonly string? _navigation;

    internal ReferenceNavigationBuilder(EntityType declaring, EntityType related, string? navigation)
    {
        _declaring = declaring;
        _related = related;
        _navigation = navigation;
    }

    /// <summary>One-to-many: <typeparamref name="TEntity"/> is the dependent.</summary>
    public virtual ReferenceCollectionBuilder<TRelatedEntity, TEntity> WithMany(Expression<Func<TRelatedEntity, IEnumerable<TEntity>?>>? navigationExpression = null)
    {
        var inverse = navigationExpression is null ? null : ExpressionMembers.GetMemberName(navigationExpression, nameof(navigationExpression));
        EntityTypeBuilder<TEntity>.MarkNavigation(_related, inverse);
        var configuration = new RelationshipConfiguration
        {
            Principal = _related,
            Dependent = _declaring,
            DependentToPrincipal = _navigation,
            PrincipalToDependent = inverse,
        };
        _declaring.Model.Relationships.Add(configuration);
        return new ReferenceCollectionBuilder<TRelatedEntity, TEntity>(configuration);
    }

    /// <summary>One-to-one. The dependent is chosen by <c>HasForeignKey&lt;TDependent&gt;</c> or by where the FK property is found.</summary>
    public virtual ReferenceReferenceBuilder<TEntity, TRelatedEntity> WithOne(Expression<Func<TRelatedEntity, TEntity?>>? navigationExpression = null)
    {
        var inverse = navigationExpression is null ? null : ExpressionMembers.GetMemberName(navigationExpression, nameof(navigationExpression));
        EntityTypeBuilder<TEntity>.MarkNavigation(_related, inverse);
        var configuration = new RelationshipConfiguration
        {
            Principal = _related,
            Dependent = _declaring,
            DependentToPrincipal = _navigation,
            PrincipalToDependent = inverse,
            IsUnique = true,
            IsDependentKnown = false,
        };
        _declaring.Model.Relationships.Add(configuration);
        return new ReferenceReferenceBuilder<TEntity, TRelatedEntity>(configuration);
    }
}

/// <summary>Returned by <c>HasMany</c>; continue with <c>WithOne</c> (REL-1).</summary>
public class CollectionNavigationBuilder<TEntity, TRelatedEntity>
    where TEntity : class
    where TRelatedEntity : class
{
    private readonly EntityType _declaring;
    private readonly EntityType _related;
    private readonly string? _navigation;

    internal CollectionNavigationBuilder(EntityType declaring, EntityType related, string? navigation)
    {
        _declaring = declaring;
        _related = related;
        _navigation = navigation;
    }

    /// <summary>One-to-many: <typeparamref name="TRelatedEntity"/> is the dependent.</summary>
    public virtual ReferenceCollectionBuilder<TEntity, TRelatedEntity> WithOne(Expression<Func<TRelatedEntity, TEntity?>>? navigationExpression = null)
    {
        var inverse = navigationExpression is null ? null : ExpressionMembers.GetMemberName(navigationExpression, nameof(navigationExpression));
        EntityTypeBuilder<TEntity>.MarkNavigation(_related, inverse);
        var configuration = new RelationshipConfiguration
        {
            Principal = _declaring,
            Dependent = _related,
            PrincipalToDependent = _navigation,
            DependentToPrincipal = inverse,
        };
        _declaring.Model.Relationships.Add(configuration);
        return new ReferenceCollectionBuilder<TEntity, TRelatedEntity>(configuration);
    }
}

/// <summary>Configures a one-to-many relationship (REL-1). Every relationship needs an explicit FK property.</summary>
public class ReferenceCollectionBuilder<TPrincipalEntity, TDependentEntity>
    where TPrincipalEntity : class
    where TDependentEntity : class
{
    internal ReferenceCollectionBuilder(RelationshipConfiguration configuration) => Configuration = configuration;

    internal RelationshipConfiguration Configuration { get; }

    /// <summary>Sets the FK: <c>d => d.CustomerId</c> or <c>d => new { d.A, d.B }</c>.</summary>
    public virtual ReferenceCollectionBuilder<TPrincipalEntity, TDependentEntity> HasForeignKey(Expression<Func<TDependentEntity, object?>> foreignKeyExpression)
    {
        ArgumentNullException.ThrowIfNull(foreignKeyExpression);
        Configuration.ForeignKeyProperties = ExpressionMembers.GetMemberNames(foreignKeyExpression, nameof(foreignKeyExpression));
        return this;
    }

    public virtual ReferenceCollectionBuilder<TPrincipalEntity, TDependentEntity> HasForeignKey(params string[] foreignKeyPropertyNames)
    {
        Configuration.ForeignKeyProperties = foreignKeyPropertyNames;
        return this;
    }

    /// <summary>Must name the primary key; alternate keys are not supported in V1.</summary>
    public virtual ReferenceCollectionBuilder<TPrincipalEntity, TDependentEntity> HasPrincipalKey(Expression<Func<TPrincipalEntity, object?>> keyExpression)
    {
        ArgumentNullException.ThrowIfNull(keyExpression);
        Configuration.PrincipalKeyProperties = ExpressionMembers.GetMemberNames(keyExpression, nameof(keyExpression));
        return this;
    }

    /// <summary>Whether every dependent must have a principal (INNER join) or not (LEFT join).</summary>
    public virtual ReferenceCollectionBuilder<TPrincipalEntity, TDependentEntity> IsRequired(bool required = true)
    {
        Configuration.IsRequired = required;
        return this;
    }
}

/// <summary>Configures a one-to-one relationship (REL-1).</summary>
public class ReferenceReferenceBuilder<TEntity, TRelatedEntity>
    where TEntity : class
    where TRelatedEntity : class
{
    internal ReferenceReferenceBuilder(RelationshipConfiguration configuration) => Configuration = configuration;

    internal RelationshipConfiguration Configuration { get; }

    /// <summary>Sets the FK on <typeparamref name="TDependentEntity"/>, which must be one of the two entity types.</summary>
    public virtual ReferenceReferenceBuilder<TEntity, TRelatedEntity> HasForeignKey<TDependentEntity>(Expression<Func<TDependentEntity, object?>> foreignKeyExpression)
        where TDependentEntity : class
    {
        ArgumentNullException.ThrowIfNull(foreignKeyExpression);
        SetDependent(typeof(TDependentEntity));
        Configuration.ForeignKeyProperties = ExpressionMembers.GetMemberNames(foreignKeyExpression, nameof(foreignKeyExpression));
        return this;
    }

    /// <summary>Must name the primary key of <typeparamref name="TPrincipalEntity"/>; alternate keys are not supported in V1.</summary>
    public virtual ReferenceReferenceBuilder<TEntity, TRelatedEntity> HasPrincipalKey<TPrincipalEntity>(Expression<Func<TPrincipalEntity, object?>> keyExpression)
        where TPrincipalEntity : class
    {
        ArgumentNullException.ThrowIfNull(keyExpression);
        if (Configuration.Dependent.ClrType == typeof(TPrincipalEntity) && Configuration.Principal.ClrType != typeof(TPrincipalEntity))
        {
            Configuration.SwapEnds();
        }

        Configuration.IsDependentKnown = true;
        Configuration.PrincipalKeyProperties = ExpressionMembers.GetMemberNames(keyExpression, nameof(keyExpression));
        return this;
    }

    public virtual ReferenceReferenceBuilder<TEntity, TRelatedEntity> IsRequired(bool required = true)
    {
        Configuration.IsRequired = required;
        return this;
    }

    private void SetDependent(Type dependent)
    {
        if (Configuration.Principal.ClrType == dependent && Configuration.Dependent.ClrType != dependent)
        {
            Configuration.SwapEnds();
        }
        else if (Configuration.Dependent.ClrType != dependent)
        {
            throw new ArgumentException($"'{dependent.Name}' is not part of the relationship between '{typeof(TEntity).Name}' and '{typeof(TRelatedEntity).Name}'.");
        }

        Configuration.IsDependentKnown = true;
    }
}

/// <summary>Model-wide configuration in <c>ConfigureConventions</c> (VAL-3).</summary>
public class ModelConfigurationBuilder
{
    internal ModelConfigurationBuilder(Model model) => Model = model;

    internal Model Model { get; }

    /// <summary>Configures every property of type <typeparamref name="TProperty"/> (and its nullable form).</summary>
    public virtual PropertiesConfigurationBuilder<TProperty> Properties<TProperty>()
        => new(Model.Configuration.GetOrAdd(typeof(TProperty)));

    /// <summary>Configures every property of type <typeparamref name="TProperty"/>.</summary>
    public virtual ModelConfigurationBuilder Properties<TProperty>(Action<PropertiesConfigurationBuilder<TProperty>> buildAction)
    {
        ArgumentNullException.ThrowIfNull(buildAction);
        buildAction(Properties<TProperty>());
        return this;
    }

    /// <summary>Maps every property of type <typeparamref name="TComplex"/> as a complex property (VAL-1).</summary>
    public virtual ModelConfigurationBuilder ComplexProperties<TComplex>()
    {
        Model.Configuration.ComplexTypes.Add(Nullable.GetUnderlyingType(typeof(TComplex)) ?? typeof(TComplex));
        return this;
    }

    /// <summary>Excludes every property and entity of type <typeparamref name="T"/>.</summary>
    public virtual ModelConfigurationBuilder IgnoreAny<T>()
    {
        Model.IgnoredTypes.Add(typeof(T));
        return this;
    }
}

/// <summary>Configures all properties of a CLR type (VAL-3).</summary>
public class PropertiesConfigurationBuilder<TProperty>
{
    internal PropertiesConfigurationBuilder(PropertyTypeConfiguration configuration) => Configuration = configuration;

    internal PropertyTypeConfiguration Configuration { get; }

    /// <summary>A provider type (built-in conversion, VAL-4) or a <c>ValueConverter</c> type.</summary>
    public virtual PropertiesConfigurationBuilder<TProperty> HaveConversion<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TConversion>()
    {
        if (typeof(Metadata.ValueConverter).IsAssignableFrom(typeof(TConversion)))
        {
            Configuration.Converter = (Metadata.ValueConverter)Activator.CreateInstance(typeof(TConversion))!;
            Configuration.ConversionError = null;
            return this;
        }

        Configuration.Converter = Metadata.Conventions.BuiltInConverterFactory.Create<TProperty, TConversion>();
        Configuration.ConversionError = Configuration.Converter is null && ModelFinalizer.Unwrap(typeof(TProperty)) != ModelFinalizer.Unwrap(typeof(TConversion))
            ? $"there is no built-in conversion from '{ModelFinalizer.TypeName(typeof(TProperty))}' to '{ModelFinalizer.TypeName(typeof(TConversion))}'."
            : null;
        return this;
    }

    public virtual PropertiesConfigurationBuilder<TProperty> HaveConversion(Metadata.ValueConverter converter)
    {
        ArgumentNullException.ThrowIfNull(converter);
        Configuration.Converter = converter;
        Configuration.ConversionError = null;
        return this;
    }

    public virtual PropertiesConfigurationBuilder<TProperty> HaveColumnType(string columnType)
    {
        Configuration.ColumnType = columnType;
        return this;
    }

    public virtual PropertiesConfigurationBuilder<TProperty> HaveMaxLength(int maxLength)
    {
        Configuration.MaxLength = maxLength;
        return this;
    }

    public virtual PropertiesConfigurationBuilder<TProperty> HavePrecision(int precision, int scale)
    {
        Configuration.Precision = precision;
        Configuration.Scale = scale;
        return this;
    }

    public virtual PropertiesConfigurationBuilder<TProperty> HavePrecision(int precision)
    {
        Configuration.Precision = precision;
        return this;
    }

    public virtual PropertiesConfigurationBuilder<TProperty> AreUnicode(bool unicode = true)
    {
        Configuration.IsUnicode = unicode;
        return this;
    }
}
