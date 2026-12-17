using System.Reflection;

namespace Rarugitu.EfMicro.Metadata.Building;

internal enum MemberKind
{
    Unknown,
    Scalar,
    Complex,
    Navigation,
    Ignored,
}

/// <summary>A CLR member of an entity or complex type, before and during classification.</summary>
internal sealed class MemberEntry(string name, Type clrType, PropertyInfo? property, FieldInfo? field, MethodInfo? setter = null)
{
    public string Name { get; } = name;

    public Type ClrType { get; } = clrType;

    /// <summary>The most derived declaration of the property, reflected from its declaring type (so private accessors are visible).</summary>
    public PropertyInfo? Property { get; } = property;

    /// <summary>The field itself (field members) or the backing field of a property without a setter.</summary>
    public FieldInfo? Field { get; } = field;

    /// <summary>
    /// The setter (or init accessor) of the property: its own, a private one on a base class, or the one of the base
    /// declaration a getter-only override inherits. <see langword="null"/> when there is none.
    /// </summary>
    public MethodInfo? Setter { get; } = setter;

    /// <summary>Whether the reflection fallback can set the member (a setter or a backing field).</summary>
    public bool CanSetByReflection => Setter is not null || Field is not null;

    public MemberKind Kind { get; set; }

    /// <summary>Whether <see cref="Kind"/> came from Fluent API configuration (which wins over attributes and conventions).</summary>
    public bool IsKindExplicit { get; set; }

    /// <summary>
    /// <see langword="false"/> when generated code says no declaration of the member has attributes
    /// (<see cref="Internal.GeneratedMember.MayHaveAttributes"/>): attribute lookups then skip reflection.
    /// </summary>
    public bool MayHaveAttributes { get; init; } = true;

    public T? GetAttribute<T>()
        where T : Attribute
    {
        if (!MayHaveAttributes)
        {
            return null;
        }

        return (T?)Property?.GetCustomAttribute(typeof(T), inherit: true) ?? (T?)Field?.GetCustomAttribute(typeof(T), inherit: true);
    }

    public bool HasAttribute<T>()
        where T : Attribute
        => GetAttribute<T>() is not null;
}
