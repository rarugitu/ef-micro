using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Rarugitu.EfMicro.Infrastructure;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Internal;

/// <summary>
/// Registry of code emitted by the EF Micro source generator (ARCHITECTURE.md §8). Generated <c>[ModuleInitializer]</c>s
/// call <see cref="RegisterEntity{T}"/> and <see cref="RegisterContext{TContext}"/>; the runtime always prefers registered
/// information and falls back to trim-safe reflection otherwise. Not intended for direct use.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedCodeRegistry
{
    private static readonly ConcurrentDictionary<Type, GeneratedEntityInfo> Entities = new();
    private static readonly ConcurrentDictionary<Type, GeneratedContextInfo> Contexts = new();

    public static void RegisterEntity<[DynamicallyAccessedMembers(DynamicTypes.Entity)] T>(GeneratedEntityInfo<T> info)
    {
        ArgumentNullException.ThrowIfNull(info);
        Entities[typeof(T)] = info;
    }

    public static void RegisterContext<TContext>(GeneratedContextInfo<TContext> info)
        where TContext : MicroContext
    {
        ArgumentNullException.ThrowIfNull(info);
        Contexts[typeof(TContext)] = info;
    }

    public static bool TryGetEntity<[DynamicallyAccessedMembers(DynamicTypes.Entity)] T>([NotNullWhen(true)] out GeneratedEntityInfo<T>? info)
    {
        info = Entities.TryGetValue(typeof(T), out var found) ? found as GeneratedEntityInfo<T> : null;
        return info is not null;
    }

    public static bool TryGetContext<TContext>([NotNullWhen(true)] out GeneratedContextInfo<TContext>? info)
        where TContext : MicroContext
    {
        info = Contexts.TryGetValue(typeof(TContext), out var found) ? found as GeneratedContextInfo<TContext> : null;
        return info is not null;
    }

    internal static GeneratedEntityInfo? FindEntity(Type type) => Entities.GetValueOrDefault(type);

    internal static GeneratedContextInfo? FindContext(Type type) => Contexts.GetValueOrDefault(type);
}

/// <summary>Generated metadata for one entity or complex type.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class GeneratedEntityInfo
{
    private protected GeneratedEntityInfo(Type type, IReadOnlyList<GeneratedPropertyAccessor> properties)
    {
        Type = type;
        Properties = properties;
    }

    public Type Type { get; }

    /// <summary>Typed accessors for mapped members (including non-public and init-only setters via <c>[UnsafeAccessor]</c>).</summary>
    public IReadOnlyList<GeneratedPropertyAccessor> Properties { get; }

    /// <summary>The constructor to use, or <see langword="null"/> to let the runtime choose by reflection.</summary>
    public abstract GeneratedConstructor? Constructor { get; }

    /// <summary>Applies the discovered <c>IEntityTypeConfiguration&lt;T&gt;</c> instances.</summary>
    public abstract void ApplyConfigurations(ModelBuilder modelBuilder);

    internal PropertyAccessor? FindAccessor(string name)
    {
        foreach (var accessor in Properties)
        {
            if (accessor.Name == name)
            {
                return accessor;
            }
        }

        return null;
    }
}

/// <summary>Generated metadata for <typeparamref name="T"/>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class GeneratedEntityInfo<[DynamicallyAccessedMembers(DynamicTypes.Entity)] T> : GeneratedEntityInfo
{
    private readonly Action<ModelBuilder>? _applyConfigurations;

    /// <param name="properties">Accessors for the mapped members.</param>
    /// <param name="constructor">The constructor binding, or <see langword="null"/> to choose by reflection.</param>
    /// <param name="applyConfigurations">Applies the <c>IEntityTypeConfiguration&lt;T&gt;</c> classes found for <typeparamref name="T"/>.</param>
    public GeneratedEntityInfo(
        IReadOnlyList<GeneratedPropertyAccessor> properties,
        GeneratedConstructor? constructor = null,
        Action<ModelBuilder>? applyConfigurations = null)
        : base(typeof(T), properties)
    {
        Constructor = constructor;
        _applyConfigurations = applyConfigurations;
    }

    public override GeneratedConstructor? Constructor { get; }

    public override void ApplyConfigurations(ModelBuilder modelBuilder) => _applyConfigurations?.Invoke(modelBuilder);
}

/// <summary>A generated accessor for one member.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class GeneratedPropertyAccessor(string name) : PropertyAccessor
{
    public string Name { get; } = name;
}

/// <summary>A generated, typed accessor. Struct declaring types must bind the member through the constructor.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class GeneratedPropertyAccessor<TDeclaring, TProperty>(
    string name,
    Func<TDeclaring, TProperty> getter,
    Action<TDeclaring, TProperty>? setter) : GeneratedPropertyAccessor(name)
{
    public Func<TDeclaring, TProperty> Getter { get; } = getter;

    public Action<TDeclaring, TProperty>? Setter { get; } = setter;

    public override bool CanSet => Setter is not null;

    public override object? GetValue(object instance) => Getter((TDeclaring)instance);

    public override void SetValue(object instance, object? value)
    {
        if (Setter is null)
        {
            throw new InvalidOperationException($"EF Micro: generated accessor '{Name}' has no setter.");
        }

        Setter((TDeclaring)instance, (TProperty)value!);
    }
}

/// <summary>A generated constructor binding: parameters bound to members, and a factory.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class GeneratedConstructor(IReadOnlyList<string> parameterMemberNames, Func<object?[], object> factory)
{
    /// <summary>For each constructor parameter, the name of the member it is bound to.</summary>
    public IReadOnlyList<string> ParameterMemberNames { get; } = parameterMemberNames;

    public Func<object?[], object> Factory { get; } = factory;
}

/// <summary>Generated information for a context type.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class GeneratedContextInfo
{
    private protected GeneratedContextInfo(IReadOnlyList<GeneratedSetInfo> sets) => Sets = sets;

    /// <summary>The <c>MicroSet&lt;T&gt;</c> properties of the context (table names come from them, MAP-1).</summary>
    public IReadOnlyList<GeneratedSetInfo> Sets { get; }

    /// <summary>Initializes auto-property <c>MicroSet&lt;T&gt;</c> properties (CTX-1).</summary>
    public abstract void InitializeSets(MicroContext context);

    /// <summary>Applies configuration classes discovered for this context.</summary>
    public abstract void ApplyConfigurations(ModelBuilder modelBuilder);
}

/// <summary>Generated information for <typeparamref name="TContext"/>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class GeneratedContextInfo<TContext>(
    IReadOnlyList<GeneratedSetInfo> sets,
    Action<TContext>? initializeSets = null,
    Action<ModelBuilder>? applyConfigurations = null) : GeneratedContextInfo(sets)
    where TContext : MicroContext
{
    public override void InitializeSets(MicroContext context) => initializeSets?.Invoke((TContext)context);

    public override void ApplyConfigurations(ModelBuilder modelBuilder) => applyConfigurations?.Invoke(modelBuilder);
}

/// <summary>A <c>MicroSet&lt;T&gt;</c> property on a context.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class GeneratedSetInfo(string propertyName, [DynamicallyAccessedMembers(DynamicTypes.Entity)] Type entityType)
{
    public string PropertyName { get; } = propertyName;

    [DynamicallyAccessedMembers(DynamicTypes.Entity)]
    public Type EntityType { get; } = entityType;
}
