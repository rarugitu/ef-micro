using System.Data.Common;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>
/// Creates entity (or complex type) instances from a row: reads every column with its type mapping (applying
/// converters), builds complex values bottom-up, calls the bound constructor and sets the remaining members through
/// <see cref="PropertyAccessor"/>s (generated when available, MAP-5/MAP-6). Built once per plan with the ordinals of
/// the columns in that plan's SQL, so materialization does no lookups per row.
/// </summary>
internal sealed class EntityMaterializer
{
    private readonly TypePlan _plan;
    private readonly IProperty[] _properties;
    private readonly int[] _ordinals;
    private readonly bool _isOptional;

    /// <summary>A materializer for <paramref name="type"/>; <paramref name="ordinals"/> are the reader ordinals of <paramref name="properties"/>.</summary>
    public EntityMaterializer(ITypeBase type, IReadOnlyList<IProperty> properties, int[] ordinals, bool isOptional = false)
    {
        _properties = properties.ToArray();
        _ordinals = ordinals;
        _isOptional = isOptional;
        var indexes = new Dictionary<IProperty, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < _properties.Length; i++)
        {
            indexes[_properties[i]] = i;
        }

        _plan = TypePlan.Create(type, indexes);
    }

    /// <summary>Materializes an instance from the current row (or <see langword="null"/> for an absent optional complex value).</summary>
    public object? Materialize(DbDataReader reader)
    {
        var values = new object?[_properties.Length];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = _properties[i].TypeMapping.ReadValue(reader, _ordinals[i]);
        }

        return _plan.Create(values, _isOptional);
    }

    private sealed class TypePlan
    {
        private readonly ITypeBase _type;
        private readonly (IProperty Property, int Index)[] _properties;
        private readonly (IComplexProperty Property, TypePlan Plan)[] _complex;
        private readonly int[] _allIndexes;
        private readonly object?[] _bindings;
        private readonly bool[] _propertyBound;
        private readonly bool[] _complexBound;

        private TypePlan(ITypeBase type, (IProperty, int)[] properties, (IComplexProperty, TypePlan)[] complex)
        {
            _type = type;
            _properties = properties;
            _complex = complex;
            _allIndexes = properties.Select(p => p.Item2).Concat(complex.SelectMany(c => c.Item2._allIndexes)).ToArray();
            var binding = type.ConstructorBinding;
            _bindings = new object?[binding.Parameters.Count];
            for (var i = 0; i < _bindings.Length; i++)
            {
                var parameter = binding.Parameters[i];
                _bindings[i] = parameter.Property is { } property
                    ? Array.FindIndex(_properties, p => ReferenceEquals(p.Property, property)) is var p && p >= 0 ? _properties[p].Index : throw Missing(property.Name)
                    : Array.FindIndex(_complex, c => ReferenceEquals(c.Property, parameter.ComplexProperty)) is var c && c >= 0 ? -1 - c : throw Missing(parameter.MemberName);
            }

            _propertyBound = _properties.Select(p => binding.Parameters.Any(b => b.MemberName == p.Property.Name)).ToArray();
            _complexBound = _complex.Select(c => binding.Parameters.Any(b => b.MemberName == c.Property.Name)).ToArray();
        }

        public static TypePlan Create(ITypeBase type, Dictionary<IProperty, int> indexes)
            => new(
                type,
                type.Properties.Select(p => (p, indexes[p])).ToArray(),
                type.ComplexProperties.Select(c => (c, Create(c.ComplexType, indexes))).ToArray());

        private InvalidOperationException Missing(string name) => new($"EF Micro: '{name}' is not part of '{_type.DisplayName}'.");

        public object? Create(object?[] values, bool isOptional)
        {
            if (isOptional && AllNull(values))
            {
                return null;
            }

            var complexValues = _complex.Length == 0 ? [] : new object?[_complex.Length];
            for (var i = 0; i < _complex.Length; i++)
            {
                complexValues[i] = _complex[i].Plan.Create(values, _complex[i].Property.IsNullable);
            }

            var binding = _type.ConstructorBinding;
            var arguments = _bindings.Length == 0 ? [] : new object?[_bindings.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                var index = (int)_bindings[i]!;
                arguments[i] = index >= 0 ? Check(binding.Parameters[i].Property!, values[index]) : complexValues[-1 - index];
            }

            var instance = binding.CreateInstance(arguments);
            for (var i = 0; i < _properties.Length; i++)
            {
                if (!_propertyBound[i])
                {
                    var (property, index) = _properties[i];
                    property.Accessor.SetValue(instance, Check(property, values[index]));
                }
            }

            for (var i = 0; i < _complex.Length; i++)
            {
                if (!_complexBound[i])
                {
                    _complex[i].Property.Accessor.SetValue(instance, complexValues[i]);
                }
            }

            return instance;
        }

        private bool AllNull(object?[] values)
        {
            foreach (var index in _allIndexes)
            {
                if (values[index] is not null)
                {
                    return false;
                }
            }

            return true;
        }

        private object? Check(IProperty property, object? value)
        {
            if (value is null && property.ClrType.IsValueType && Nullable.GetUnderlyingType(property.ClrType) is null)
            {
                throw new InvalidOperationException(
                    $"EF Micro: the column '{property.ColumnName}' returned NULL for the non-nullable property '{_type.DisplayName}.{property.Name}' of type '{property.ClrType.Name}'. "
                    + "Make the property nullable or fix the data.");
            }

            return value;
        }
    }
}

/// <summary>How to shape one entity of a plan: its columns, key, and the navigations loaded with it (REL-3).</summary>
internal sealed class EntityShaperInfo(IEntityType entityType, EntityMaterializer materializer, int[] keyOrdinals, bool isNullable)
{
    public IEntityType EntityType { get; } = entityType;

    public EntityMaterializer Materializer { get; } = materializer;

    /// <summary>The ordinals of the primary key columns; empty for keyless entities (no identity resolution).</summary>
    public int[] KeyOrdinals { get; } = keyOrdinals;

    public bool IsNullable { get; } = isNullable;

    /// <summary>Included reference navigations, read from the same row.</summary>
    public List<(Metadata.INavigation Navigation, EntityShaperInfo Target)> References { get; } = [];

    /// <summary>Included collection navigations, filled from later rows or statements.</summary>
    public List<(Metadata.INavigation Navigation, int Node)> Collections { get; } = [];
}

/// <summary>Reads the provider value of a column for keys (no converter needed to compare).</summary>
internal static class KeyReader
{
    /// <summary>The key of the current row (the value, or a <see cref="CompositeKey"/>), or <see langword="null"/> when a part is NULL.</summary>
    public static object? Read(DbDataReader reader, int[] ordinals)
    {
        if (ordinals.Length == 1)
        {
            return reader.IsDBNull(ordinals[0]) ? null : reader.GetValue(ordinals[0]);
        }

        if (ordinals.Length == 0)
        {
            return CompositeKey.Empty;
        }

        var values = new object[ordinals.Length];
        for (var i = 0; i < ordinals.Length; i++)
        {
            if (reader.IsDBNull(ordinals[i]))
            {
                return null;
            }

            values[i] = reader.GetValue(ordinals[i]);
        }

        return new CompositeKey(values);
    }
}

/// <summary>A multi-column key with value equality.</summary>
internal sealed class CompositeKey(object[] values) : IEquatable<CompositeKey>
{
    public static readonly CompositeKey Empty = new([]);

    private readonly object[] _values = values;

    public bool Equals(CompositeKey? other)
    {
        if (other is null || other._values.Length != _values.Length)
        {
            return false;
        }

        for (var i = 0; i < _values.Length; i++)
        {
            if (!KeyEquals(_values[i], other._values[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is CompositeKey other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var value in _values)
        {
            hash.Add(value is byte[] bytes ? bytes.Length : value.GetHashCode());
        }

        return hash.ToHashCode();
    }

    internal static bool KeyEquals(object a, object b)
        => a is byte[] x && b is byte[] y ? x.AsSpan().SequenceEqual(y) : a.Equals(b);
}

/// <summary>Equality for key objects (single values or <see cref="CompositeKey"/>s), with binary keys compared by content.</summary>
internal sealed class KeyComparer : IEqualityComparer<object>
{
    public static readonly KeyComparer Instance = new();

    public new bool Equals(object? x, object? y) => x is null ? y is null : y is not null && CompositeKey.KeyEquals(x, y);

    public int GetHashCode(object obj) => obj is byte[] bytes ? bytes.Length : obj.GetHashCode();
}
