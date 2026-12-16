namespace Rarugitu.EfMicro;

/// <summary>Specifies the primary key of an entity type, including composite keys (MAP-2, MAP-7).</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class PrimaryKeyAttribute : Attribute
{
    public PrimaryKeyAttribute(string propertyName, params string[] additionalPropertyNames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        ArgumentNullException.ThrowIfNull(additionalPropertyNames);
        PropertyNames = [propertyName, .. additionalPropertyNames];
    }

    /// <summary>The properties that make up the key, in order.</summary>
    public IReadOnlyList<string> PropertyNames { get; }
}

/// <summary>Marks an entity type as keyless: read-only, mapped to a table or view (MAP-8).</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class KeylessAttribute : Attribute;

/// <summary>Configures the precision and scale of a decimal or date/time property (MAP-2, MAP-9).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
public sealed class PrecisionAttribute : Attribute
{
    public PrecisionAttribute(int precision, int scale)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(precision);
        ArgumentOutOfRangeException.ThrowIfNegative(scale);
        Precision = precision;
        Scale = scale;
    }

    public PrecisionAttribute(int precision)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(precision);
        Precision = precision;
    }

    public int Precision { get; }

    public int? Scale { get; }
}

/// <summary>Configures whether a string property is stored as Unicode (MAP-2, MAP-9).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
public sealed class UnicodeAttribute(bool unicode = true) : Attribute
{
    public bool IsUnicode { get; } = unicode;
}
