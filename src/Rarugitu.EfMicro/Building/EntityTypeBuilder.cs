using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata.Building;

namespace Rarugitu.EfMicro;

/// <summary>Configures an entity type (MAP-3). Mirrors EF Core's <c>EntityTypeBuilder&lt;TEntity&gt;</c>.</summary>
public class EntityTypeBuilder<TEntity>
    where TEntity : class
{
    internal EntityTypeBuilder(EntityType entityType)
    {
        EntityType = entityType;
        entityType.IsConfiguredExplicitly = true;
    }

    internal EntityType EntityType { get; }

    /// <summary>Maps the entity type to a table.</summary>
    public virtual EntityTypeBuilder<TEntity> ToTable(string? name) => ToTable(name, schema: null);

    /// <summary>Maps the entity type to a table in a schema.</summary>
    public virtual EntityTypeBuilder<TEntity> ToTable(string? name, string? schema)
    {
        EntityType.Model.EnsureMutable();
        EntityType.ConfiguredTableName = name;
        EntityType.ConfiguredSchema = schema;
        EntityType.ConfiguredIsView = false;
        return this;
    }

    /// <summary>Maps the entity type to a table and configures table-level options such as triggers.</summary>
    public virtual EntityTypeBuilder<TEntity> ToTable(string? name, Action<TableBuilder<TEntity>> buildAction) => ToTable(name, null, buildAction);

    /// <summary>Maps the entity type to a table in a schema and configures table-level options such as triggers.</summary>
    public virtual EntityTypeBuilder<TEntity> ToTable(string? name, string? schema, Action<TableBuilder<TEntity>> buildAction)
    {
        ArgumentNullException.ThrowIfNull(buildAction);
        ToTable(name, schema);
        buildAction(new TableBuilder<TEntity>(EntityType));
        return this;
    }

    /// <summary>Maps the entity type to a view. Keyless view types are read-only (MAP-8).</summary>
    public virtual EntityTypeBuilder<TEntity> ToView(string? name) => ToView(name, null);

    /// <summary>Maps the entity type to a view in a schema.</summary>
    public virtual EntityTypeBuilder<TEntity> ToView(string? name, string? schema)
    {
        EntityType.Model.EnsureMutable();
        EntityType.ConfiguredTableName = name;
        EntityType.ConfiguredSchema = schema;
        EntityType.ConfiguredIsView = true;
        return this;
    }

    /// <summary>Sets the primary key: <c>e => e.Id</c> or <c>e => new { e.A, e.B }</c> (MAP-7).</summary>
    public virtual KeyBuilder<TEntity> HasKey(Expression<Func<TEntity, object?>> keyExpression)
    {
        ArgumentNullException.ThrowIfNull(keyExpression);
        return HasKey(ExpressionMembers.GetMemberNames(keyExpression, nameof(keyExpression)).ToArray());
    }

    /// <summary>Sets the primary key by property names.</summary>
    public virtual KeyBuilder<TEntity> HasKey(params string[] propertyNames)
    {
        ArgumentNullException.ThrowIfNull(propertyNames);
        if (propertyNames.Length == 0)
        {
            throw new ArgumentException("At least one key property is required.", nameof(propertyNames));
        }

        EntityType.Model.EnsureMutable();
        foreach (var name in propertyNames)
        {
            EntityType.GetOrCreateProperty(name);
        }

        EntityType.ConfiguredKey = propertyNames;
        EntityType.ConfiguredIsKeyless = false;
        return new KeyBuilder<TEntity>(EntityType);
    }

    /// <summary>Marks the entity type keyless: it can be queried but not written (MAP-8).</summary>
    public virtual EntityTypeBuilder<TEntity> HasNoKey()
    {
        EntityType.Model.EnsureMutable();
        EntityType.ConfiguredIsKeyless = true;
        EntityType.ConfiguredKey = null;
        return this;
    }

    /// <summary>Configures a scalar property.</summary>
    public virtual PropertyBuilder<TProperty> Property<TProperty>(Expression<Func<TEntity, TProperty>> propertyExpression)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);
        return new PropertyBuilder<TProperty>(EntityType.GetOrCreateProperty(ExpressionMembers.GetMemberName(propertyExpression, nameof(propertyExpression))));
    }

    /// <summary>Configures a scalar property by name.</summary>
    public virtual PropertyBuilder<TProperty> Property<TProperty>(string propertyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        var property = EntityType.GetOrCreateProperty(propertyName);
        if (property.ClrType != typeof(TProperty))
        {
            throw new ArgumentException($"The property '{EntityType.DisplayName}.{propertyName}' is of type '{property.ClrType.Name}', not '{typeof(TProperty).Name}'.", nameof(propertyName));
        }

        return new PropertyBuilder<TProperty>(property);
    }

    /// <summary>Excludes a property from the model.</summary>
    public virtual EntityTypeBuilder<TEntity> Ignore(Expression<Func<TEntity, object?>> propertyExpression)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);
        return Ignore(ExpressionMembers.GetMemberName(propertyExpression, nameof(propertyExpression)));
    }

    /// <summary>Excludes a property from the model by name.</summary>
    public virtual EntityTypeBuilder<TEntity> Ignore(string propertyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        EntityType.Ignore(propertyName);
        return this;
    }

    /// <summary>Configures a reference navigation to the principal (REL-1).</summary>
    public virtual ReferenceNavigationBuilder<TEntity, TRelatedEntity> HasOne<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TRelatedEntity>(
        Expression<Func<TEntity, TRelatedEntity?>>? navigationExpression = null)
        where TRelatedEntity : class
    {
        var related = EntityType.Model.GetOrAddEntityType(typeof(TRelatedEntity));
        var name = navigationExpression is null ? null : ExpressionMembers.GetMemberName(navigationExpression, nameof(navigationExpression));
        MarkNavigation(EntityType, name);
        return new ReferenceNavigationBuilder<TEntity, TRelatedEntity>(EntityType, related, name);
    }

    /// <summary>Configures a collection navigation to dependents (REL-1).</summary>
    public virtual CollectionNavigationBuilder<TEntity, TRelatedEntity> HasMany<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TRelatedEntity>(
        Expression<Func<TEntity, IEnumerable<TRelatedEntity>?>>? navigationExpression = null)
        where TRelatedEntity : class
    {
        var related = EntityType.Model.GetOrAddEntityType(typeof(TRelatedEntity));
        var name = navigationExpression is null ? null : ExpressionMembers.GetMemberName(navigationExpression, nameof(navigationExpression));
        MarkNavigation(EntityType, name);
        return new CollectionNavigationBuilder<TEntity, TRelatedEntity>(EntityType, related, name);
    }

    /// <summary>Configures a complex property (VAL-1).</summary>
    public virtual ComplexPropertyBuilder<TComplex> ComplexProperty<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TComplex>(Expression<Func<TEntity, TComplex>> propertyExpression)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);
        var name = ExpressionMembers.GetMemberName(propertyExpression, nameof(propertyExpression));
        return new ComplexPropertyBuilder<TComplex>(EntityType.GetOrCreateComplexProperty(name, ComplexClrType<TComplex>()));
    }

    /// <summary>Configures a complex property (VAL-1).</summary>
    public virtual EntityTypeBuilder<TEntity> ComplexProperty<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TComplex>(
        Expression<Func<TEntity, TComplex>> propertyExpression,
        Action<ComplexPropertyBuilder<TComplex>> buildAction)
    {
        ArgumentNullException.ThrowIfNull(buildAction);
        buildAction(ComplexProperty(propertyExpression));
        return this;
    }

    /// <summary>Sets the unnamed global query filter; <see langword="null"/> removes it (FLT-1).</summary>
    public virtual EntityTypeBuilder<TEntity> HasQueryFilter(Expression<Func<TEntity, bool>>? filter)
    {
        EntityType.SetQueryFilter(null, filter, applyToWrites: false);
        return this;
    }

    /// <summary>
    /// Sets a named global query filter; <see langword="null"/> removes it (FLT-1). With <paramref name="applyToWrites"/>
    /// the filter also constrains <c>UpdateAsync</c>/<c>DeleteAsync</c> (FLT-5).
    /// </summary>
    public virtual EntityTypeBuilder<TEntity> HasQueryFilter(string filterKey, Expression<Func<TEntity, bool>>? filter, bool applyToWrites = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(filterKey);
        EntityType.SetQueryFilter(filterKey, filter, applyToWrites);
        return this;
    }

    /// <summary>Declares a database trigger, which switches inserts to a trigger-safe read-back on SQL Server (WRT-7).</summary>
    public virtual EntityTypeBuilder<TEntity> HasTrigger(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        EntityType.Model.EnsureMutable();
        if (!EntityType.TriggerList.Contains(name))
        {
            EntityType.TriggerList.Add(name);
        }

        return this;
    }

    internal static void MarkNavigation(TypeBase type, string? name)
    {
        if (name is null)
        {
            return;
        }

        var member = type.GetMember(name);
        member.Kind = MemberKind.Navigation;
        member.IsKindExplicit = true;
        type.PropertyList.RemoveAll(p => p.Name == name);
    }

    [return: DynamicallyAccessedMembers(DynamicTypes.Entity)]
    internal static Type ComplexClrType<[DynamicallyAccessedMembers(DynamicTypes.Entity)] TComplex>()
        => Nullable.GetUnderlyingType(typeof(TComplex)) is { } underlying ? TypeDiscovery.ResolveMapped(underlying) : typeof(TComplex);
}

/// <summary>Configures the primary key. Returned by <c>HasKey</c>.</summary>
public class KeyBuilder<TEntity>
    where TEntity : class
{
    internal KeyBuilder(EntityType entityType) => EntityType = entityType;

    internal EntityType EntityType { get; }
}

/// <summary>Configures table-level options. Returned by <c>ToTable(name, t => ...)</c>.</summary>
public class TableBuilder<TEntity>
    where TEntity : class
{
    internal TableBuilder(EntityType entityType) => EntityType = entityType;

    internal EntityType EntityType { get; }

    /// <summary>Declares a database trigger on the table (WRT-7).</summary>
    public virtual TableBuilder<TEntity> HasTrigger(string name)
    {
        new EntityTypeBuilder<TEntity>(EntityType).HasTrigger(name);
        return this;
    }
}
