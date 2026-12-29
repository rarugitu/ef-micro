using System.Globalization;

namespace Rarugitu.EfMicro.Metadata;

/// <summary>Stores an enum as its name (VAL-4).</summary>
/// <remarks>
/// Reading matches the name exactly first, then ignoring case (as EF Core); a number in the text is read as that value.
/// Any other text is an error (an <see cref="ArgumentException"/>, reported with the column and property when an entity
/// is materialized).
/// </remarks>
public sealed class EnumToStringConverter<TEnum>() : ValueConverter<TEnum, string>(
    v => v.ToString(),
    v => EnumNames.Parse<TEnum>(v))
    where TEnum : struct, Enum;

/// <summary>Reads enum names stored as text (M-12): an exact match first, then a match that ignores case.</summary>
internal static class EnumNames
{
    public static TEnum Parse<TEnum>(string value)
        where TEnum : struct, Enum
        => Enum.TryParse<TEnum>(value, ignoreCase: false, out var exact) ? exact : Enum.Parse<TEnum>(value, ignoreCase: true);

    public static object Parse(Type enumType, string value)
        => Enum.TryParse(enumType, value, ignoreCase: false, out var exact) ? exact : Enum.Parse(enumType, value, ignoreCase: true);
}

/// <summary>Reads enums stored as a number of any type, or as their name.</summary>
internal static class EnumNumbers
{
    /// <summary>The number becomes the underlying type first: <see cref="Enum.ToObject(Type, object)"/> takes no decimal, double or float.</summary>
    public static object ToEnum(Type enumType, object value)
        => Enum.ToObject(enumType, Convert.ChangeType(value, Enum.GetUnderlyingType(enumType), CultureInfo.InvariantCulture));

    /// <summary><see cref="Convert.ChangeType(object, Type, IFormatProvider)"/>, which cannot convert to an enum itself.</summary>
    public static object ChangeType(object value, Type type)
        => !type.IsEnum ? Convert.ChangeType(value, type, CultureInfo.InvariantCulture)
            : value is string name ? EnumNames.Parse(type, name)
            : ToEnum(type, value);
}

/// <summary>Stores an enum as a number (VAL-4). Enums are stored as their underlying number by default.</summary>
public sealed class EnumToNumberConverter<TEnum, TNumber>() : ValueConverter<TEnum, TNumber>(
    v => (TNumber)Convert.ChangeType(v, typeof(TNumber), CultureInfo.InvariantCulture),
    v => (TEnum)EnumNumbers.ToEnum(typeof(TEnum), v))
    where TEnum : struct, Enum
    where TNumber : struct
{
    internal override bool StoresEnumNumber => true;
}

/// <summary>Stores a <see cref="Guid"/> as a string in the "D" format (VAL-4).</summary>
public sealed class GuidToStringConverter() : ValueConverter<Guid, string>(
    v => v.ToString("D"),
    v => Guid.Parse(v));

/// <summary>Stores a <see cref="Guid"/> as 16 bytes (VAL-4).</summary>
public sealed class GuidToBytesConverter() : ValueConverter<Guid, byte[]>(
    v => v.ToByteArray(),
    v => new Guid(v));

/// <summary>Stores a <see cref="bool"/> as 0 or 1 (VAL-4).</summary>
public sealed class BoolToZeroOneConverter<TProvider>() : ValueConverter<bool, TProvider>(
    v => (TProvider)Convert.ChangeType(v ? 1 : 0, typeof(TProvider), CultureInfo.InvariantCulture),
    v => !Equals(v, (TProvider)Convert.ChangeType(0, typeof(TProvider), CultureInfo.InvariantCulture)))
    where TProvider : struct;

/// <summary>Stores a <see cref="bool"/> as one of two strings (VAL-4).</summary>
/// <remarks>
/// Reading accepts exactly the two strings, compared case-insensitively; any other text is an error (a
/// <see cref="FormatException"/>, reported with the column and property when an entity is materialized) rather than
/// <see langword="false"/>. <c>HasConversion&lt;string&gt;()</c> on a <see cref="bool"/> uses <c>"false"</c>/<c>"true"</c>.
/// </remarks>
public sealed class BoolToStringConverter(string falseValue, string trueValue) : ValueConverter<bool, string>(
    v => v ? trueValue : falseValue,
    v => BoolToStringConverter.Parse(v, falseValue, trueValue))
{
    internal static bool Parse(string value, string falseValue, string trueValue)
        => string.Equals(value, trueValue, StringComparison.OrdinalIgnoreCase)
           || (string.Equals(value, falseValue, StringComparison.OrdinalIgnoreCase)
               ? false
               : throw new FormatException($"EF Micro: the stored text is not a boolean value of this conversion: expected '{trueValue}' or '{falseValue}' (case-insensitive)."));
}

/// <summary>Converts between two <see cref="IConvertible"/> types (for example <c>int</c> ↔ <c>long</c>).</summary>
public sealed class CastingConverter<TModel, TProvider>() : ValueConverter<TModel, TProvider>(
    v => (TProvider)Convert.ChangeType(v, Nullable.GetUnderlyingType(typeof(TProvider)) ?? typeof(TProvider), CultureInfo.InvariantCulture)!,
    v => (TModel)EnumNumbers.ChangeType(v!, Nullable.GetUnderlyingType(typeof(TModel)) ?? typeof(TModel)));
