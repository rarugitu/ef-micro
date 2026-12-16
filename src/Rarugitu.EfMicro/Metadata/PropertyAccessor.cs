namespace Rarugitu.EfMicro.Metadata;

/// <summary>
/// Reads and writes a mapped member. Generated code supplies typed accessors (ARCHITECTURE.md §8);
/// otherwise a trim-safe reflection fallback is used.
/// </summary>
public abstract class PropertyAccessor
{
    /// <summary>Whether <see cref="SetValue"/> is supported (a setter, init accessor or backing field exists).</summary>
    public abstract bool CanSet { get; }

    public abstract object? GetValue(object instance);

    public abstract void SetValue(object instance, object? value);
}
