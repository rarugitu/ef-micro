using System.Data.Common;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>
/// Creates entity instances from a row: reads every column with its type mapping (applying converters), builds complex
/// values bottom-up, calls the bound constructor and sets the remaining members through <see cref="PropertyAccessor"/>s
/// (generated when available, MAP-5/MAP-6). One materializer per entity type, cached on the context services.
/// </summary>
internal sealed class EntityMaterializer
{
    private readonly IEntityType _entityType;
    private readonly TypePlan _plan;
    private readonly int _columnCount;

    public EntityMaterializer(IEntityType entityType)
    {
        _entityType = entityType;
        var ordinals = new Dictionary<IProperty, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < entityType.ColumnProperties.Count; i++)
        {
            ordinals[entityType.ColumnProperties[i]] = i;
        }

        _columnCount = ordinals.Count;
        _plan = TypePlan.Create(entityType, ordinals);
    }

    public IEntityType EntityType => _entityType;

    /// <summary>Materializes an entity from columns starting at <paramref name="offset"/>, in <see cref="IEntityType.ColumnProperties"/> order.</summary>
    public object Materialize(DbDataReader reader, int offset)
    {
        var values = new object?[_columnCount];
        var properties = _entityType.ColumnProperties;
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = properties[i].TypeMapping.ReadValue(reader, offset + i);
        }

        return _plan.Create(values, isOptional: false)!;
    }

    private sealed class TypePlan
    {
        private readonly ITypeBase _type;
        private readonly (IProperty Property, int Ordinal)[] _properties;
        private readonly (IComplexProperty Property, TypePlan Plan)[] _complex;
        private readonly int[] _allOrdinals;

        private TypePlan(ITypeBase type, (IProperty, int)[] properties, (IComplexProperty, TypePlan)[] complex)
        {
            _type = type;
            _properties = properties;
            _complex = complex;
            _allOrdinals = properties.Select(p => p.Item2).Concat(complex.SelectMany(c => c.Item2._allOrdinals)).ToArray();
        }

        public static TypePlan Create(ITypeBase type, Dictionary<IProperty, int> ordinals)
            => new(
                type,
                type.Properties.Select(p => (p, ordinals[p])).ToArray(),
                type.ComplexProperties.Select(c => (c, Create(c.ComplexType, ordinals))).ToArray());

        public object? Create(object?[] values, bool isOptional)
        {
            if (isOptional && _allOrdinals.All(o => values[o] is null))
            {
                return null;
            }

            var complexValues = new object?[_complex.Length];
            for (var i = 0; i < _complex.Length; i++)
            {
                complexValues[i] = _complex[i].Plan.Create(values, _complex[i].Property.IsNullable);
            }

            var binding = _type.ConstructorBinding;
            var arguments = binding.Parameters.Count == 0 ? [] : new object?[binding.Parameters.Count];
            for (var i = 0; i < arguments.Length; i++)
            {
                var parameter = binding.Parameters[i];
                arguments[i] = parameter.Property is { } property
                    ? Check(property, values[Ordinal(property)])
                    : complexValues[Array.FindIndex(_complex, c => c.Property == parameter.ComplexProperty)];
            }

            var instance = binding.CreateInstance(arguments);

            foreach (var (property, ordinal) in _properties)
            {
                if (!IsBound(binding, property.Name))
                {
                    property.Accessor.SetValue(instance, Check(property, values[ordinal]));
                }
            }

            for (var i = 0; i < _complex.Length; i++)
            {
                if (!IsBound(binding, _complex[i].Property.Name))
                {
                    _complex[i].Property.Accessor.SetValue(instance, complexValues[i]);
                }
            }

            return instance;
        }

        private int Ordinal(IProperty property)
        {
            foreach (var (p, ordinal) in _properties)
            {
                if (ReferenceEquals(p, property))
                {
                    return ordinal;
                }
            }

            throw new InvalidOperationException($"EF Micro: property '{property.Name}' is not part of '{_type.DisplayName}'.");
        }

        private static bool IsBound(ConstructorBinding binding, string memberName)
        {
            foreach (var parameter in binding.Parameters)
            {
                if (parameter.MemberName == memberName)
                {
                    return true;
                }
            }

            return false;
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
