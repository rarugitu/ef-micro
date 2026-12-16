using System.Linq.Expressions;
using System.Reflection;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Metadata;

/// <summary>The read-only, validated model of a context type. Built once per context type and provider (CTX-3).</summary>
public interface IModel
{
    /// <summary>All entity types, in registration order.</summary>
    IReadOnlyList<IEntityType> EntityTypes { get; }

    /// <summary>The naming convention applied to table and column names.</summary>
    NamingConvention NamingConvention { get; }

    /// <summary>The default schema, or <see langword="null"/> for the provider's default.</summary>
    string? DefaultSchema { get; }

    /// <summary>Finds the entity type mapped to <paramref name="clrType"/>.</summary>
    IEntityType? FindEntityType(Type clrType);

    /// <summary>Gets the entity type mapped to <paramref name="clrType"/>, or throws an actionable exception.</summary>
    IEntityType GetEntityType(Type clrType);
}

/// <summary>A type whose members map to columns: an entity type or a complex type.</summary>
public interface ITypeBase
{
    [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(Infrastructure.DynamicTypes.Entity)]
    Type ClrType { get; }

    /// <summary>A display name for messages, e.g. <c>Customer</c> or <c>Customer.Address#Address</c>.</summary>
    string DisplayName { get; }

    /// <summary>The scalar properties declared directly on this type.</summary>
    IReadOnlyList<IProperty> Properties { get; }

    /// <summary>The complex properties declared directly on this type.</summary>
    IReadOnlyList<IComplexProperty> ComplexProperties { get; }

    /// <summary>How instances are created: a constructor and the members bound to its parameters.</summary>
    ConstructorBinding ConstructorBinding { get; }

    /// <summary>The entity type whose table holds this type's columns.</summary>
    IEntityType ContainingEntityType { get; }

    IProperty? FindProperty(string name);

    IComplexProperty? FindComplexProperty(string name);
}

/// <summary>An entity type mapped to a table or view.</summary>
public interface IEntityType : ITypeBase
{
    /// <summary>The table or view name.</summary>
    string TableName { get; }

    /// <summary>The schema, or <see langword="null"/> for the default.</summary>
    string? Schema { get; }

    /// <summary>Whether the entity type is mapped to a view (<c>ToView</c>).</summary>
    bool IsView { get; }

    /// <summary>The primary key, or <see langword="null"/> for keyless entity types.</summary>
    IKey? PrimaryKey { get; }

    /// <summary>Whether the entity type is keyless (read-only, MAP-8).</summary>
    bool IsKeyless { get; }

    /// <summary>All column-mapped properties including those of (nested) complex types, in column order.</summary>
    IReadOnlyList<IProperty> ColumnProperties { get; }

    IReadOnlyList<INavigation> Navigations { get; }

    /// <summary>Relationships where this entity type is the dependent (it holds the FK).</summary>
    IReadOnlyList<IForeignKey> ForeignKeys { get; }

    /// <summary>Relationships where this entity type is the principal.</summary>
    IReadOnlyList<IForeignKey> ReferencingForeignKeys { get; }

    /// <summary>Global query filters (FLT-1). Unnamed filters have a <see langword="null"/> name.</summary>
    IReadOnlyList<IQueryFilter> QueryFilters { get; }

    /// <summary>Database triggers declared with <c>HasTrigger</c> (WRT-7).</summary>
    IReadOnlyList<string> Triggers { get; }

    /// <summary>The concurrency token, if any (CON-1, CON-2).</summary>
    IProperty? ConcurrencyToken { get; }

    INavigation? FindNavigation(string name);
}

/// <summary>A complex type (value object) whose members map to columns of the owner's table (VAL-1).</summary>
public interface IComplexType : ITypeBase
{
    /// <summary>The property that holds this complex type.</summary>
    IComplexProperty ComplexProperty { get; }
}

/// <summary>A property whose value is a complex type.</summary>
public interface IComplexProperty
{
    string Name { get; }

    Type ClrType { get; }

    ITypeBase DeclaringType { get; }

    IComplexType ComplexType { get; }

    /// <summary>Whether the property may be <see langword="null"/> (VAL-2). A null value maps to NULL in all its columns.</summary>
    bool IsNullable { get; }

    PropertyInfo? PropertyInfo { get; }

    FieldInfo? FieldInfo { get; }

    PropertyAccessor Accessor { get; }
}

/// <summary>A scalar property mapped to a column.</summary>
public interface IProperty
{
    string Name { get; }

    Type ClrType { get; }

    ITypeBase DeclaringType { get; }

    /// <summary>The entity type whose table holds the column.</summary>
    IEntityType DeclaringEntityType { get; }

    /// <summary>The complex properties leading from the entity to this property (empty for entity-level properties).</summary>
    IReadOnlyList<IComplexProperty> ComplexPath { get; }

    bool IsNullable { get; }

    string ColumnName { get; }

    /// <summary>The configured store type (<c>HasColumnType</c>/<c>[Column(TypeName)]</c>), or <see langword="null"/>.</summary>
    string? ColumnType { get; }

    int? MaxLength { get; }

    int? Precision { get; }

    int? Scale { get; }

    bool? IsUnicode { get; }

    ValueGenerated ValueGenerated { get; }

    /// <summary>Whether the value is generated on the client before insert (<c>Guid</c> keys use version 7, MAP-10).</summary>
    bool IsClientGenerated { get; }

    bool IsConcurrencyToken { get; }

    bool IsRowVersion { get; }

    ConcurrencyTokenKind ConcurrencyTokenKind { get; }

    bool IsPrimaryKey { get; }

    bool IsForeignKey { get; }

    /// <summary>The user-configured converter (explicit or model-wide), if any. Built-in provider conversions live on <see cref="TypeMapping"/>.</summary>
    ValueConverter? ValueConverter { get; }

    /// <summary>The provider mapping, including any converter, used for parameters, literals and reads.</summary>
    TypeMapping TypeMapping { get; }

    PropertyInfo? PropertyInfo { get; }

    FieldInfo? FieldInfo { get; }

    /// <summary>Reads and writes the property on an instance of <see cref="DeclaringType"/>.</summary>
    PropertyAccessor Accessor { get; }
}

/// <summary>A primary key.</summary>
public interface IKey
{
    IReadOnlyList<IProperty> Properties { get; }

    IEntityType DeclaringEntityType { get; }
}

/// <summary>A relationship. Every relationship has an explicit FK property on the dependent (REL-1).</summary>
public interface IForeignKey
{
    IReadOnlyList<IProperty> Properties { get; }

    IKey PrincipalKey { get; }

    IEntityType DeclaringEntityType { get; }

    IEntityType PrincipalEntityType { get; }

    INavigation? DependentToPrincipal { get; }

    INavigation? PrincipalToDependent { get; }

    /// <summary>Whether every dependent must have a principal (INNER join) or not (LEFT join).</summary>
    bool IsRequired { get; }

    /// <summary>Whether the relationship is one-to-one.</summary>
    bool IsUnique { get; }
}

/// <summary>A navigation property.</summary>
public interface INavigation
{
    string Name { get; }

    Type ClrType { get; }

    IEntityType DeclaringEntityType { get; }

    IEntityType TargetEntityType { get; }

    bool IsCollection { get; }

    IForeignKey ForeignKey { get; }

    /// <summary>Whether the navigation is declared on the dependent (it points at the principal).</summary>
    bool IsOnDependent { get; }

    INavigation? Inverse { get; }

    PropertyInfo? PropertyInfo { get; }

    FieldInfo? FieldInfo { get; }

    PropertyAccessor Accessor { get; }
}

/// <summary>A global query filter (FLT-1..FLT-5).</summary>
public interface IQueryFilter
{
    /// <summary>The filter key, or <see langword="null"/> for the unnamed filter set with <c>HasQueryFilter(filter)</c>.</summary>
    string? Name { get; }

    /// <summary>The predicate, a lambda over the entity type. May reference the context that built the model (FLT-3).</summary>
    LambdaExpression Filter { get; }

    /// <summary>Whether the filter also constrains <c>UpdateAsync</c>/<c>DeleteAsync</c> (FLT-5).</summary>
    bool ApplyToWrites { get; }

    IEntityType EntityType { get; }
}

/// <summary>When a property value is generated by the database or the client.</summary>
public enum ValueGenerated
{
    Never,
    OnAdd,
    OnAddOrUpdate,
}

/// <summary>The kind of optimistic concurrency token (CON-1, CON-2).</summary>
public enum ConcurrencyTokenKind
{
    None,

    /// <summary>A database-generated token: SQL Server <c>rowversion</c> or PostgreSQL <c>xmin</c>.</summary>
    RowVersion,

    /// <summary>An application-managed <c>int</c>/<c>long</c> counter, checked and incremented in the same statement.</summary>
    VersionCounter,
}
