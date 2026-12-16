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
internal sealed class MemberEntry(string name, Type clrType, PropertyInfo? property, FieldInfo? field)
{
    public string Name { get; } = name;

    public Type ClrType { get; } = clrType;

    public PropertyInfo? Property { get; } = property;

    /// <summary>The field itself (field members) or the backing field of a property without a setter.</summary>
    public FieldInfo? Field { get; } = field;

    public MemberKind Kind { get; set; }

    /// <summary>Whether <see cref="Kind"/> came from Fluent API configuration (which wins over attributes and conventions).</summary>
    public bool IsKindExplicit { get; set; }

    public T? GetAttribute<T>()
        where T : Attribute
        => (T?)Property?.GetCustomAttribute(typeof(T), inherit: true) ?? (T?)Field?.GetCustomAttribute(typeof(T), inherit: true);

    public bool HasAttribute<T>()
        where T : Attribute
        => GetAttribute<T>() is not null;
}
