using System.Globalization;

namespace Rarugitu.EfMicro.Metadata.Conventions;

/// <summary>
/// Non-generic converters for conversions chosen at runtime (enum defaults, provider type substitution).
/// They avoid <c>MakeGenericType</c> so they stay NativeAOT-safe.
/// </summary>
internal static class RuntimeConverters
{
    /// <summary>Enum ↔ its underlying number (the default enum mapping, MAP-9).</summary>
    public static ValueConverter EnumToUnderlying(Type enumType) => new EnumToUnderlyingConverter(enumType);

    /// <summary>Converts between two <see cref="IConvertible"/> types, e.g. <c>ushort</c> → <c>int</c>.</summary>
    public static ValueConverter Casting(Type modelType, Type providerType) => new CastingConverter(modelType, providerType);

    /// <summary>Enum ↔ name.</summary>
    public static ValueConverter EnumToString(Type enumType) => new EnumToStringConverter(enumType);

    /// <summary>
    /// The <see cref="EnumToString"/> converter: the store holds the enum's name, as <c>ToString()</c> writes it. Names are
    /// read exactly first, then ignoring case (<see cref="EnumNames"/>).
    /// </summary>
    internal sealed class EnumToStringConverter(Type enumType)
        : DelegateConverter(
            enumType,
            typeof(string),
            v => v!.ToString(),
            v => EnumNames.Parse(enumType, (string)v!));

    /// <summary>
    /// The default enum conversion. Its own type, so typed shapers can recognize it and read the underlying number without
    /// boxing (the value's bits are the enum's bits).
    /// </summary>
    internal sealed class EnumToUnderlyingConverter(Type enumType)
        : DelegateConverter(
            enumType,
            Enum.GetUnderlyingType(enumType),
            v => Convert.ChangeType(v, Enum.GetUnderlyingType(enumType), CultureInfo.InvariantCulture),
            v => Enum.ToObject(enumType, v!))
    {
        internal override bool StoresEnumNumber => true;
    }

    /// <summary>
    /// A <see cref="Casting"/> converter: the store holds the same value in another type (a byte in a smallint, a char in
    /// a one-character string), so queries can compare and compute in the store type (M-1).
    /// </summary>
    internal sealed class CastingConverter(Type modelType, Type providerType)
        : DelegateConverter(
            modelType,
            providerType,
            v => Convert.ChangeType(v, providerType, CultureInfo.InvariantCulture),
            v => Convert.ChangeType(v, modelType, CultureInfo.InvariantCulture));

    internal class DelegateConverter(Type model, Type provider, Func<object?, object?> to, Func<object?, object?> from)
        : ValueConverter(model, provider)
    {
        public override Func<object?, object?> ConvertToProvider { get; } = to;

        public override Func<object?, object?> ConvertFromProvider { get; } = from;
    }
}

/// <summary>
/// Creates the built-in converter for <c>HasConversion&lt;TProvider&gt;()</c> / <c>HaveConversion&lt;TProvider&gt;()</c> (VAL-3, VAL-4).
/// Runs in a generic context, so no runtime generic instantiation is needed.
/// </summary>
internal static class BuiltInConverterFactory
{
    public static ValueConverter? Create<TModel, TProvider>()
    {
        var model = Nullable.GetUnderlyingType(typeof(TModel)) ?? typeof(TModel);
        var provider = Nullable.GetUnderlyingType(typeof(TProvider)) ?? typeof(TProvider);

        if (model == provider)
        {
            return null;
        }

        if (model.IsEnum)
        {
            if (provider == typeof(string))
            {
                return RuntimeConverters.EnumToString(model);
            }

            if (IsNumeric(provider))
            {
                return new Typed(model, provider,
                    v => Convert.ChangeType(v, provider, CultureInfo.InvariantCulture),
                    v => Enum.ToObject(model, Convert.ChangeType(v, Enum.GetUnderlyingType(model), CultureInfo.InvariantCulture)!));
            }
        }

        if (model == typeof(Guid))
        {
            if (provider == typeof(string))
            {
                return new GuidToStringConverter();
            }

            if (provider == typeof(byte[]))
            {
                return new GuidToBytesConverter();
            }
        }

        if (model == typeof(bool) && IsNumeric(provider))
        {
            return new Typed(model, provider,
                v => Convert.ChangeType((bool)v! ? 1 : 0, provider, CultureInfo.InvariantCulture),
                v => Convert.ToInt64(v, CultureInfo.InvariantCulture) != 0);
        }

        if (model == typeof(bool) && provider == typeof(string))
        {
            return new BoolToStringConverter("false", "true");
        }

        if ((IsNumeric(model) || model == typeof(char)) && (IsNumeric(provider) || provider == typeof(string)))
        {
            return RuntimeConverters.Casting(model, provider);
        }

        if (model == typeof(char) && provider == typeof(string))
        {
            return RuntimeConverters.Casting(model, provider);
        }

        if (provider == typeof(string) && (model == typeof(DateTime) || model == typeof(DateTimeOffset) || model == typeof(DateOnly) || model == typeof(TimeOnly) || model == typeof(TimeSpan)))
        {
            return new Typed(model, provider,
                v => ((IFormattable)v!).ToString(model == typeof(TimeSpan) ? "c" : "O", CultureInfo.InvariantCulture),
                v => ParseTemporal(model, (string)v!));
        }

        return null;
    }

    internal static bool IsNumeric(Type type)
        => type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
           || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong)
           || type == typeof(float) || type == typeof(double) || type == typeof(decimal);

    private static object ParseTemporal(Type type, string value)
    {
        var c = CultureInfo.InvariantCulture;
        if (type == typeof(DateTime))
        {
            return DateTime.Parse(value, c, DateTimeStyles.RoundtripKind);
        }

        if (type == typeof(DateTimeOffset))
        {
            return DateTimeOffset.Parse(value, c, DateTimeStyles.RoundtripKind);
        }

        if (type == typeof(DateOnly))
        {
            return DateOnly.Parse(value, c);
        }

        if (type == typeof(TimeOnly))
        {
            return TimeOnly.Parse(value, c);
        }

        return TimeSpan.Parse(value, c);
    }

    internal sealed class Typed(Type model, Type provider, Func<object?, object?> to, Func<object?, object?> from)
        : ValueConverter(model, provider)
    {
        public override Func<object?, object?> ConvertToProvider { get; } = to;

        public override Func<object?, object?> ConvertFromProvider { get; } = from;

        internal override bool StoresEnumNumber => ModelClrType.IsEnum;
    }
}
