using System;

namespace Rarugitu.EfMicro.Generator
{
    // Incremental pipeline models: plain data with value equality, no symbols or syntax (cache-friendly).

    /// <summary>A context class deriving from <c>MicroContext</c> and the types reachable from it.</summary>
    internal sealed record ContextModel(
        string FullyQualifiedName,
        string ClassName,
        string DisplayName,
        bool CanRegister,
        EquatableArray<SetModel> Sets,
        EquatableArray<string> ReachableTypes,
        EquatableArray<string> ManuallyAppliedConfigurations,
        EquatableArray<EntityModel> Entities);

    internal enum SetInitKind
    {
        /// <summary>Computed property (<c>=&gt; Set&lt;T&gt;()</c>): nothing to initialize.</summary>
        None,

        /// <summary>Auto-property: assign the backing field.</summary>
        BackingField,

        /// <summary>A property with a setter or init accessor.</summary>
        Setter,
    }

    /// <summary>A <c>MicroSet&lt;T&gt;</c> property of a context.</summary>
    internal sealed record SetModel(
        string PropertyName,
        string EntityTypeName,
        string SetTypeName,
        SetInitKind InitKind,
        string DeclaringTypeName,
        string? BackingFieldName,
        AccessKind Getter,
        string GetterName,
        AccessKind Setter,
        string? SetterName);

    internal enum AccessKind
    {
        None,
        Direct,
        UnsafeMethod,
        UnsafeField,
    }

    /// <summary>An entity or complex type reachable from a context.</summary>
    internal sealed record EntityModel(
        string FullyQualifiedName,
        string TypeOfName,
        string ReflectionName,
        string AssemblyName,
        bool IsStruct,
        bool IsAccessible,
        bool IsComplete,
        EquatableArray<MemberModel> Members,
        EquatableArray<ConstructorModel> Constructors,
        bool HasConstructors,
        EquatableArray<string> PreservedOperators) : IEquatable<EntityModel>;

    internal enum NullabilityKind
    {
        Unknown,
        NotNull,
        Nullable,
    }

    internal enum CollectionKind
    {
        None,
        List,
        HashSet,
        Collection,
        ObservableCollection,
        Array,
    }

    /// <summary>A mappable member: a public instance property with a getter.</summary>
    internal sealed record MemberModel(
        string Name,
        string TypeName,
        AccessKind Getter,
        string GetterName,
        string GetterDeclaringType,
        AccessKind Setter,
        string? SetterName,
        string SetterDeclaringType,
        NullabilityKind Nullability,
        CollectionKind Collection,
        string? CollectionElementType) : IEquatable<MemberModel>;

    /// <summary>A bindable constructor.</summary>
    internal sealed record ConstructorModel(
        EquatableArray<ParameterModel> Parameters,
        bool IsPublic,
        bool UseUnsafeAccessor,
        bool IsImplicitStructDefault) : IEquatable<ConstructorModel>;

    internal sealed record ParameterModel(string Name, string TypeName, string TypeOfName) : IEquatable<ParameterModel>;

    /// <summary>An <c>IEntityTypeConfiguration&lt;T&gt;</c> implementation.</summary>
    internal sealed record ConfigurationModel(
        string FullyQualifiedName,
        EquatableArray<string> EntityTypes,
        bool CanApply,
        bool UseUnsafeConstructor) : IEquatable<ConfigurationModel>;
}
