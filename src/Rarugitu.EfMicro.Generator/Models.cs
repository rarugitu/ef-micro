using System;

namespace Rarugitu.EfMicro.Generator
{
    // Incremental pipeline models: plain data with value equality, no symbols or syntax (cache-friendly).

    /// <summary>A context class deriving from <c>MicroContext</c> and the types reachable from it.</summary>
    /// <param name="FullyQualifiedName">The context's name in generated code.</param>
    /// <param name="ClassName">An identifier derived from the name, for the generated class and file.</param>
    /// <param name="DisplayName">The name for messages.</param>
    /// <param name="CanRegister">
    /// Whether generated code can describe the context fully (<c>RegisterContext</c>). Otherwise only its configuration
    /// classes are registered, under <paramref name="ContextTypeExpression"/>, and the runtime reflects over its sets.
    /// </param>
    /// <param name="ContextTypeExpression">
    /// A C# expression for the context's <c>System.Type</c> (a generic type definition for generic contexts), or
    /// <see langword="null"/> when generated code cannot name the context; it is then looked up by <paramref name="ReflectionName"/>.
    /// </param>
    /// <param name="ReflectionName">The runtime type name (<c>Outer+Inner</c>), for <c>Type.GetType</c>.</param>
    /// <param name="Sets">The <c>MicroSet&lt;T&gt;</c> properties (empty unless <paramref name="CanRegister"/>).</param>
    /// <param name="ReachableTypes">The full names of <paramref name="Entities"/>.</param>
    /// <param name="ManuallyConfiguredEntities">
    /// Entity types the context (or a base context, or a helper method they call) applies an <c>IEntityTypeConfiguration</c>
    /// to by hand, in any form: the generator applies no configuration class to them in this context (S-2).
    /// </param>
    /// <param name="Entities">The entity and complex types the context reaches.</param>
    /// <param name="SuppressedDiagnostics">Diagnostic IDs (experimental, obsolete with an ID) the context file must suppress.</param>
    internal sealed record ContextModel(
        string FullyQualifiedName,
        string ClassName,
        string DisplayName,
        bool CanRegister,
        string? ContextTypeExpression,
        string ReflectionName,
        EquatableArray<SetModel> Sets,
        EquatableArray<string> ReachableTypes,
        EquatableArray<string> ManuallyConfiguredEntities,
        EquatableArray<EntityModel> Entities,
        EquatableArray<string> SuppressedDiagnostics);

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
        string DynamicDependencyName,
        string AssemblyName,
        bool IsStruct,
        bool IsAccessible,
        bool IsComplete,
        EquatableArray<MemberModel> Members,
        EquatableArray<ConstructorModel> Constructors,
        bool HasConstructors,
        EquatableArray<string> PreservedOperators,
        EquatableArray<string> SuppressedDiagnostics) : IEquatable<EntityModel>;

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
        bool UseUnsafeConstructor,
        EquatableArray<string> SuppressedDiagnostics) : IEquatable<ConfigurationModel>;

    /// <summary>A configuration class the generator applies to a context, and the entity types it applies it for.</summary>
    internal sealed record AppliedConfiguration(ConfigurationModel Configuration, EquatableArray<string> EntityTypes) : IEquatable<AppliedConfiguration>;
}
