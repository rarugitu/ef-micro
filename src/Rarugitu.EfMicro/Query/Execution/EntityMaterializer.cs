using System.Data.Common;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>
/// Creates entity (or complex type) instances from a row. Built once per plan with the ordinals of the columns in that
/// plan's SQL, so materialization does no lookups per row.
/// <para>
/// The fast path reads each column with its typed getter and stores it through the generated setter
/// (<see cref="ColumnSetter"/>): no per-row arrays and no boxing for types the standard mappings read, and NULL tests
/// only for nullable columns. Constructor-bound members still go through an argument array (the generated factory takes
/// one), and members without a generated accessor or with a converter go through the type mapping and the accessor.
/// </para>
/// <para>
/// The checked path is the reference behavior: it reads every column through <see cref="TypeMapping.ReadValue"/>
/// (NULL-tested, converted), then builds complex values bottom-up, calls the bound constructor and sets the remaining
/// members (MAP-5/MAP-6). Optional complex values use it (all columns NULL means no value), and a row the fast path can't
/// read (the provider's typed getter refused a column: a NULL in a column whose property is not nullable, or a value of
/// another type) is re-read with it, so the error names the column and the property. Only those read errors are retried:
/// an exception from a constructor, a setter or a converter is not, so user code does not run twice for a row (M-12).
/// </para>
/// <para>
/// A NULL in the column of a property that is not nullable is an error, also for reference types (a <c>string</c>
/// declared non-nullable, or configured with <c>IsRequired()</c>), as in EF Core (M-12).
/// </para>
/// </summary>
internal sealed class EntityMaterializer
{
    private readonly ITypeBase _type;
    private readonly IProperty[] _properties;
    private readonly int[] _ordinals;
    private readonly bool _isOptional;
    private FastPlan? _fast;
    private TypePlan? _checked;

    /// <summary>A materializer for <paramref name="type"/>; <paramref name="ordinals"/> are the reader ordinals of <paramref name="properties"/>.</summary>
    public EntityMaterializer(ITypeBase type, IReadOnlyList<IProperty> properties, int[] ordinals, bool isOptional = false)
    {
        _type = type;
        _properties = properties.ToArray();
        _ordinals = ordinals;
        _isOptional = isOptional;
        if (!isOptional)
        {
            _fast = new FastPlan(type, OrdinalMap());
        }
    }

    /// <summary>Materializes an instance from the current row (or <see langword="null"/> for an absent optional complex value).</summary>
    public object? Materialize(DbDataReader reader)
    {
        if (_fast is { } fast)
        {
            try
            {
                return fast.Create(reader);
            }
            catch (Exception e) when (e is InvalidCastException or OverflowException or System.Data.SqlTypes.SqlNullValueException)
            {
                // The provider's typed getter refused a column (Npgsql throws InvalidCastException for NULL, SqlClient
                // SqlNullValueException; a column of another type can overflow): re-read the row with the checked path,
                // which reports the column and the property.
            }
        }

        return MaterializeChecked(reader);
    }

    private object? MaterializeChecked(DbDataReader reader)
    {
        var plan = _checked ??= TypePlan.Create(_type, IndexMap());
        var values = new object?[_properties.Length];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = ReadProperty(_properties[i], reader, _ordinals[i]);
        }

        return plan.Create(values, _isOptional);
    }

    private Dictionary<IProperty, int> IndexMap()
    {
        var indexes = new Dictionary<IProperty, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < _properties.Length; i++)
        {
            indexes[_properties[i]] = i;
        }

        return indexes;
    }

    private Dictionary<IProperty, int> OrdinalMap()
    {
        var ordinals = new Dictionary<IProperty, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < _properties.Length; i++)
        {
            ordinals[_properties[i]] = _ordinals[i];
        }

        return ordinals;
    }

    /// <summary>
    /// Reads a column through the property's mapping (and converter). Conversion failures (a text that is not an enum
    /// name or a stored boolean, an overflow, a value of an unexpected type) name the column and the property (M-8,
    /// M-12); the value itself is left to the inner exception.
    /// </summary>
    internal static object? ReadProperty(IProperty property, DbDataReader reader, int ordinal)
    {
        try
        {
            return property.TypeMapping.ReadValue(reader, ordinal);
        }
        catch (Exception e) when (e is FormatException or OverflowException or InvalidCastException or ArgumentException)
        {
            throw new InvalidOperationException(
                $"EF Micro: the value of the column '{property.ColumnName}' could not be read into the property '{property.DeclaringType.DisplayName}.{property.Name}' of type '{Metadata.Building.ModelFinalizer.TypeName(property.ClrType)}'"
                + (property.TypeMapping.Converter is not null ? " through its value converter" : string.Empty)
                + $" ({e.GetType().Name}). See the inner exception.",
                e);
        }
    }

    /// <summary>The NULL check of the checked path: NULL is an error for a property that is not nullable (M-12).</summary>
    internal static object? CheckNotNull(IProperty property, object? value)
    {
        if (value is null && (!property.IsNullable || (property.ClrType.IsValueType && Nullable.GetUnderlyingType(property.ClrType) is null)))
        {
            throw new InvalidOperationException(
                $"EF Micro: the column '{property.ColumnName}' returned NULL for the non-nullable property '{property.DeclaringType.DisplayName}.{property.Name}' of type '{property.ClrType.Name}'. "
                + "Make the property nullable or fix the data.");
        }

        return value;
    }

    /// <summary>The fast path for one type: constructor arguments, typed column setters and nested complex values.</summary>
    private sealed class FastPlan
    {
        private readonly ConstructorBinding _binding;
        private readonly Argument[] _arguments;
        private readonly ColumnSetter[] _setters;
        private readonly (PropertyAccessor Accessor, EntityMaterializer Materializer)[] _complex;

        public FastPlan(ITypeBase type, Dictionary<IProperty, int> ordinals)
        {
            _binding = type.ConstructorBinding;
            var bound = new HashSet<string>(_binding.Parameters.Select(p => p.MemberName), StringComparer.Ordinal);
            _arguments = new Argument[_binding.Parameters.Count];
            for (var i = 0; i < _arguments.Length; i++)
            {
                var parameter = _binding.Parameters[i];
                if (parameter.Property is { } property)
                {
                    _arguments[i] = new Argument(property, ordinals.TryGetValue(property, out var ordinal) ? ordinal : throw Missing(type, property.Name), null);
                }
                else
                {
                    var complex = parameter.ComplexProperty!;
                    _arguments[i] = new Argument(null, -1, Nested(complex, ordinals) ?? throw Missing(type, parameter.MemberName));
                }
            }

            var setters = new List<ColumnSetter>();
            foreach (var property in type.Properties)
            {
                if (!bound.Contains(property.Name))
                {
                    var ordinal = ordinals.TryGetValue(property, out var o) ? o : throw Missing(type, property.Name);
                    setters.Add(ColumnSetter.Create(property, ordinal, property.IsNullable));
                }
            }

            _setters = setters.ToArray();
            var complexSetters = new List<(PropertyAccessor, EntityMaterializer)>();
            foreach (var complex in type.ComplexProperties)
            {
                if (!bound.Contains(complex.Name))
                {
                    complexSetters.Add((complex.Accessor, Nested(complex, ordinals) ?? throw Missing(type, complex.Name)));
                }
            }

            _complex = complexSetters.ToArray();
        }

        private static EntityMaterializer? Nested(IComplexProperty complex, Dictionary<IProperty, int> ordinals)
        {
            var properties = Translation.QueryTranslator.AllProperties(complex.ComplexType).ToList();
            var columns = new int[properties.Count];
            for (var i = 0; i < columns.Length; i++)
            {
                if (!ordinals.TryGetValue(properties[i], out columns[i]))
                {
                    return null;
                }
            }

            return new EntityMaterializer(complex.ComplexType, properties, columns, complex.IsNullable);
        }

        private static InvalidOperationException Missing(ITypeBase type, string name) => new($"EF Micro: '{name}' is not part of '{type.DisplayName}'.");

        public object Create(DbDataReader reader)
        {
            object instance;
            if (_arguments.Length == 0)
            {
                instance = _binding.CreateInstance([]);
            }
            else
            {
                var values = new object?[_arguments.Length];
                for (var i = 0; i < values.Length; i++)
                {
                    var argument = _arguments[i];
                    values[i] = argument.Property is { } property
                        ? CheckNotNull(property, ReadProperty(property, reader, argument.Ordinal))
                        : argument.Complex!.Materialize(reader);
                }

                instance = _binding.CreateInstance(values);
            }

            foreach (var setter in _setters)
            {
                setter.Set(instance, reader);
            }

            foreach (var (accessor, materializer) in _complex)
            {
                accessor.SetValue(instance, materializer.Materialize(reader));
            }

            return instance;
        }

        private readonly record struct Argument(IProperty? Property, int Ordinal, EntityMaterializer? Complex);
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

        private static object? Check(IProperty property, object? value) => CheckNotNull(property, value);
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

    /// <summary>
    /// Whether rows are looked up in the identity map (REL-4). Off only when every row is necessarily a different entity:
    /// the plan's only entity, read from its own table with no joins (see <c>PlanCompiler</c>).
    /// </summary>
    public bool ResolveIdentity { get; set; } = true;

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

    /// <summary>
    /// The identifier of a result row (the root, a collection's parent or element): like <see cref="Read"/>, but a NULL
    /// part is a value (Distinct, GroupBy and set-operation columns, the optional side of a left join), read as
    /// <see cref="DBNull.Value"/>. Never <see langword="null"/>.
    /// </summary>
    public static object ReadIdentifier(DbDataReader reader, int[] ordinals)
    {
        if (ordinals.Length == 1)
        {
            return reader.IsDBNull(ordinals[0]) ? DBNull.Value : reader.GetValue(ordinals[0]);
        }

        if (ordinals.Length == 0)
        {
            return CompositeKey.Empty;
        }

        var values = new object[ordinals.Length];
        for (var i = 0; i < ordinals.Length; i++)
        {
            values[i] = reader.IsDBNull(ordinals[i]) ? DBNull.Value : reader.GetValue(ordinals[i]);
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
