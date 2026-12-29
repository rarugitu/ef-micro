using System.Linq.Expressions;
using System.Reflection;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Metadata.Conventions;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Translation;

/// <summary>
/// Whether two stored values of the same model value are equal in the database, so SQL can compare and combine them. Every
/// property has its own converter instance, so converters are compared by what they do, as far as that can be known.
/// </summary>
internal static class StoredValueComparer
{
    public static bool AreComparable(TypeMapping left, TypeMapping right, IModel model)
    {
        var (a, b) = (left.Converter, right.Converter);
        if (ReferenceEquals(a, b) || (KeepsType(a) && KeepsType(b)))
        {
            // Without a conversion the store types are the database's business (int and bigint, text and varchar(10)).
            // One that keeps the type usually normalizes the value (a DateTime's Kind, a rounding).
            return a is null || b is null || !IsKnownDifferent(a, b);
        }

        return (IsStoredAsNumber(left) && IsStoredAsNumber(right))
               || (IsStoredAsText(left) && IsStoredAsText(right))
               || (a is not null && b is not null && (HaveSameConversion(a, b) || AreRelatedKeys(left, right, model)));
    }

    private static bool KeepsType(ValueConverter? converter) => converter is null || converter.ModelClrType == converter.ProviderClrType;

    /// <summary>The value itself as a number of some size: a number, an enum's number, a char's code.</summary>
    private static bool IsStoredAsNumber(TypeMapping mapping)
        => BuiltInConverterFactory.IsNumeric(mapping.ProviderClrType)
           && mapping.Converter switch
           {
               null => true,
               { ModelClrType.IsEnum: true } converter => converter.StoresEnumNumber || BuiltInKind(converter) is not null,
               var converter => BuiltInKind(converter) == typeof(CastingConverter<,>),
           };

    /// <summary>The value itself as text: a string or a char.</summary>
    private static bool IsStoredAsText(TypeMapping mapping)
        => mapping.ProviderClrType == typeof(string)
           && (mapping.Converter is null || (mapping.Converter.ModelClrType == typeof(char) && BuiltInKind(mapping.Converter) is not null));

    private static bool HaveSameConversion(ValueConverter a, ValueConverter b)
    {
        if (a.ModelClrType != b.ModelClrType || a.ProviderClrType != b.ProviderClrType || IsKnownDifferent(a, b))
        {
            return false;
        }

        if (HasFewValues(a.ModelClrType))
        {
            return true; // compared for every value
        }

        if (BuiltInKind(a) is { } kind)
        {
            return kind == BuiltInKind(b);
        }

        if (a.Composition is var (outerA, innerA) && b.Composition is var (outerB, innerB))
        {
            return HaveSameConversion(outerA, outerB) && HaveSameConversion(innerA, innerB);
        }

        if (a.ConvertToProviderLambda is { } lambdaA && b.ConvertToProviderLambda is { } lambdaB)
        {
            return ExpressionEqualityComparer.Instance.Equals(CapturedValueReader.Read(lambdaA), CapturedValueReader.Read(lambdaB));
        }

        // The code of the converter can't be read: two instances of one class are taken to do the same.
        return a.GetType() == b.GetType();
    }

    /// <summary>Whether the converters store some value of an enum or a bool differently.</summary>
    private static bool IsKnownDifferent(ValueConverter a, ValueConverter b)
    {
        var type = a.ModelClrType;
        if (type != b.ModelClrType || !(type.IsEnum || type == typeof(bool)))
        {
            return false;
        }

        try
        {
            foreach (var value in type.IsEnum ? Enum.GetValuesAsUnderlyingType(type) : new[] { false, true })
            {
                var model = type.IsEnum ? Enum.ToObject(type, value) : value;
                if (!Equals(a.ConvertToProvider(model), b.ConvertToProvider(model)))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception)
        {
            return true; // a converter that does not accept every value
        }
    }

    private static bool HasFewValues(Type type) => type == typeof(bool) || (type.IsEnum && !type.IsDefined(typeof(FlagsAttribute), inherit: false));

    /// <summary>Identifies the built-in conversions that depend only on their types.</summary>
    private static Type? BuiltInKind(ValueConverter converter)
    {
        switch (converter)
        {
            case RuntimeConverters.EnumToStringConverter:
                return typeof(EnumToStringConverter<>);
            case RuntimeConverters.EnumToUnderlyingConverter:
                return typeof(EnumToNumberConverter<,>);
            case RuntimeConverters.CastingConverter:
                return typeof(CastingConverter<,>);
            case BuiltInConverterFactory.Typed:
                return converter.ModelClrType.IsEnum ? typeof(EnumToNumberConverter<,>) : typeof(BuiltInConverterFactory.Typed);
            case GuidToStringConverter or GuidToBytesConverter:
                return converter.GetType();
        }

        var type = converter.GetType();
        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
        return definition == typeof(EnumToStringConverter<>) || definition == typeof(EnumToNumberConverter<,>) || definition == typeof(CastingConverter<,>) ? definition : null;
    }

    /// <summary>
    /// Whether the mappings belong to a foreign key and its principal key, or to foreign keys of one principal: the
    /// relationship says that their stored values match.
    /// </summary>
    private static bool AreRelatedKeys(TypeMapping left, TypeMapping right, IModel model) => Principals(left, model).Overlaps(Principals(right, model));

    private static HashSet<IProperty> Principals(TypeMapping mapping, IModel model)
    {
        var found = new HashSet<IProperty>(ReferenceEqualityComparer.Instance);
        foreach (var property in model.EntityTypes.SelectMany(e => e.ColumnProperties).Where(p => ReferenceEquals(p.TypeMapping, mapping)))
        {
            Add(property);
        }

        return found;

        void Add(IProperty property)
        {
            if (!found.Add(property))
            {
                return;
            }

            foreach (var foreignKey in model.EntityTypes.SelectMany(e => e.ForeignKeys))
            {
                for (var i = 0; i < foreignKey.Properties.Count; i++)
                {
                    if (ReferenceEquals(foreignKey.Properties[i], property))
                    {
                        Add(foreignKey.PrincipalKey.Properties[i]);
                    }
                }
            }
        }
    }

    /// <summary>Replaces what a converter's lambda captures (its constructor's arguments) by the values.</summary>
    private sealed class CapturedValueReader : ExpressionVisitor
    {
        public static Expression Read(LambdaExpression lambda) => new CapturedValueReader().Visit(lambda);

        protected override Expression VisitMember(MemberExpression node)
            => node is { Member: FieldInfo field } && Visit(node.Expression) is ConstantExpression { Value: { } target }
                ? Expression.Constant(field.GetValue(target), node.Type)
                : base.VisitMember(node);
    }
}
