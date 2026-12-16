using System.Data.Common;
using System.Runtime.CompilerServices;
using Rarugitu.EfMicro.Metadata.Conventions;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>
/// Reads a column as <typeparamref name="T"/> with the reader's typed getter (<c>GetInt32</c>, <c>GetString</c>,
/// <c>GetFieldValue&lt;T&gt;</c>, ...), without boxing. <typeparamref name="T"/> is a model type: a type the standard
/// mappings read, its <see cref="Nullable{T}"/>, or an enum (or nullable enum) read through its underlying number.
/// The <c>typeof</c> tests are constants per instantiation, so each instantiation compiles to one getter call, also
/// under NativeAOT (the instantiations come from the generated accessors).
/// </summary>
internal static class TypedReader<T>
{
    private static readonly Type Underlying = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);

    /// <summary>Whether a value of <typeparamref name="T"/> can be <see langword="null"/> (a reference type or a <see cref="Nullable{T}"/>).</summary>
    public static readonly bool CanBeNull = !typeof(T).IsValueType || Nullable.GetUnderlyingType(typeof(T)) is not null;

    /// <summary>The number type an enum <typeparamref name="T"/> is read as, or <see langword="null"/>.</summary>
    private static readonly Type? EnumUnderlying = Underlying.IsEnum ? Enum.GetUnderlyingType(Underlying) : null;

    /// <summary>
    /// Whether <paramref name="mapping"/>'s reads can be replaced by <see cref="Read"/>: a standard mapping of the same type
    /// without a converter, or the default enum conversion to the enum's own underlying type.
    /// </summary>
    public static bool CanRead(TypeMapping mapping)
    {
        if (!mapping.HasTypedRead)
        {
            return false;
        }

        if (mapping.Converter is null)
        {
            return mapping.ProviderClrType == Underlying && IsReadable(Underlying);
        }

        return mapping.Converter is RuntimeConverters.EnumToUnderlyingConverter converter
               && converter.ModelClrType == Underlying
               && EnumUnderlying is { } number
               && mapping.ProviderClrType == number
               && (number == typeof(int) || number == typeof(long) || number == typeof(short) || number == typeof(byte));
    }

    private static bool IsReadable(Type type)
        => type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(bool)
           || type == typeof(decimal) || type == typeof(double) || type == typeof(float) || type == typeof(string) || type == typeof(Guid)
           || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly)
           || type == typeof(TimeSpan) || type == typeof(byte[]);

    /// <summary>Reads a non-NULL column. Call only when <see cref="CanRead"/> returned <see langword="true"/>.</summary>
    public static T Read(DbDataReader reader, int ordinal)
    {
        if (typeof(T) == typeof(string))
        {
            return (T)(object)reader.GetString(ordinal);
        }

        if (typeof(T) == typeof(byte[]))
        {
            return (T)(object)reader.GetFieldValue<byte[]>(ordinal);
        }

        if (typeof(T) == typeof(int) || typeof(T) == typeof(int?))
        {
            return As(reader.GetInt32(ordinal));
        }

        if (typeof(T) == typeof(long) || typeof(T) == typeof(long?))
        {
            return As(reader.GetInt64(ordinal));
        }

        if (typeof(T) == typeof(bool) || typeof(T) == typeof(bool?))
        {
            return As(reader.GetBoolean(ordinal));
        }

        if (typeof(T) == typeof(decimal) || typeof(T) == typeof(decimal?))
        {
            return As(reader.GetDecimal(ordinal));
        }

        if (typeof(T) == typeof(DateTime) || typeof(T) == typeof(DateTime?))
        {
            return As(reader.GetDateTime(ordinal));
        }

        if (typeof(T) == typeof(Guid) || typeof(T) == typeof(Guid?))
        {
            return As(reader.GetGuid(ordinal));
        }

        if (typeof(T) == typeof(double) || typeof(T) == typeof(double?))
        {
            return As(reader.GetDouble(ordinal));
        }

        if (typeof(T) == typeof(float) || typeof(T) == typeof(float?))
        {
            return As(reader.GetFloat(ordinal));
        }

        if (typeof(T) == typeof(short) || typeof(T) == typeof(short?))
        {
            return As(reader.GetInt16(ordinal));
        }

        if (typeof(T) == typeof(byte) || typeof(T) == typeof(byte?))
        {
            return As(reader.GetByte(ordinal));
        }

        if (typeof(T) == typeof(DateTimeOffset) || typeof(T) == typeof(DateTimeOffset?))
        {
            return As(reader.GetFieldValue<DateTimeOffset>(ordinal));
        }

        if (typeof(T) == typeof(DateOnly) || typeof(T) == typeof(DateOnly?))
        {
            return As(reader.GetFieldValue<DateOnly>(ordinal));
        }

        if (typeof(T) == typeof(TimeOnly) || typeof(T) == typeof(TimeOnly?))
        {
            return As(reader.GetFieldValue<TimeOnly>(ordinal));
        }

        if (typeof(T) == typeof(TimeSpan) || typeof(T) == typeof(TimeSpan?))
        {
            return As(reader.GetFieldValue<TimeSpan>(ordinal));
        }

        return ReadEnum(reader, ordinal);
    }

    /// <summary>An enum (or nullable enum) read as its underlying number; the default converter keeps the bits.</summary>
    private static T ReadEnum(DbDataReader reader, int ordinal)
    {
        T result = default!;
        if (EnumUnderlying == typeof(int))
        {
            Write(ref result, reader.GetInt32(ordinal));
        }
        else if (EnumUnderlying == typeof(long))
        {
            Write(ref result, reader.GetInt64(ordinal));
        }
        else if (EnumUnderlying == typeof(short))
        {
            Write(ref result, reader.GetInt16(ordinal));
        }
        else
        {
            Write(ref result, reader.GetByte(ordinal));
        }

        return result;
    }

    /// <summary>Stores <paramref name="value"/> as the enum value of <paramref name="target"/> (and sets HasValue for a nullable enum).</summary>
    private static void Write<TNumber>(ref T target, TNumber value)
        where TNumber : struct
    {
        if (CanBeNull)
        {
            // Nullable<TEnum> has the same layout as Nullable<TNumber> when TEnum's underlying type is TNumber.
            Unsafe.As<T, TNumber?>(ref target) = value;
        }
        else
        {
            Unsafe.As<T, TNumber>(ref target) = value;
        }
    }

    private static T As<TValue>(TValue value)
        where TValue : struct
    {
        if (typeof(T) == typeof(TValue))
        {
            return Unsafe.As<TValue, T>(ref value);
        }

        TValue? nullable = value;
        return Unsafe.As<TValue?, T>(ref nullable);
    }
}
