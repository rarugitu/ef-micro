using System.Reflection;

namespace Rarugitu.EfMicro.Metadata;

/// <summary>How instances of an entity or complex type are created (MAP-5).</summary>
public sealed class ConstructorBinding
{
    private readonly Func<object?[], object> _factory;

    public ConstructorBinding(ConstructorInfo? constructor, IReadOnlyList<ParameterBinding> parameters, Func<object?[], object> factory)
    {
        Constructor = constructor;
        Parameters = parameters;
        _factory = factory;
    }

    /// <summary>The bound constructor; <see langword="null"/> for the implicit parameterless constructor of a struct, or generated factories.</summary>
    public ConstructorInfo? Constructor { get; }

    /// <summary>The members bound to constructor parameters, in parameter order.</summary>
    public IReadOnlyList<ParameterBinding> Parameters { get; }

    /// <summary>Creates an instance; <paramref name="arguments"/> holds one value per <see cref="Parameters"/> entry.</summary>
    public object CreateInstance(object?[] arguments) => _factory(arguments);
}

/// <summary>A constructor parameter bound to a scalar or complex property.</summary>
public sealed class ParameterBinding(string parameterName, Type parameterType, IProperty? property, IComplexProperty? complexProperty)
{
    public string ParameterName { get; } = parameterName;

    public Type ParameterType { get; } = parameterType;

    public IProperty? Property { get; } = property;

    public IComplexProperty? ComplexProperty { get; } = complexProperty;

    /// <summary>The bound member name.</summary>
    public string MemberName => Property?.Name ?? ComplexProperty!.Name;
}
