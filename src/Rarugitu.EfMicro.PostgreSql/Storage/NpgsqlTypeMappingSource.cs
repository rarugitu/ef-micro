using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.PostgreSql.Storage;

/// <summary>PostgreSQL type mappings for every MAP-9 type.</summary>
[Experimental("EFMICRO001")]
public sealed class NpgsqlTypeMappingSource : TypeMappingSource
{
    public static readonly NpgsqlTypeMappingSource Instance = new();

    private static readonly TypeMapping Bool = new BoolTypeMapping("boolean");
    private static readonly TypeMapping Short = new ShortTypeMapping("smallint");
    private static readonly TypeMapping Int = new IntTypeMapping("integer");
    private static readonly TypeMapping Long = new LongTypeMapping("bigint");
    private static readonly TypeMapping Float = new FloatTypeMapping("real");
    private static readonly TypeMapping Double = new DoubleTypeMapping("double precision");
    private static readonly TypeMapping Text = new NpgsqlStringTypeMapping("text");
    private static readonly TypeMapping Guid = new NpgsqlGuidTypeMapping();
    private static readonly TypeMapping Bytea = new NpgsqlByteArrayTypeMapping();
    private static readonly TypeMapping DateTime = new NpgsqlDateTimeTypeMapping();
    private static readonly TypeMapping DateTimeOffset = new NpgsqlDateTimeOffsetTypeMapping();
    private static readonly TypeMapping DateOnly = new NpgsqlDateOnlyTypeMapping();
    private static readonly TypeMapping TimeOnly = new NpgsqlTimeOnlyTypeMapping();
    private static readonly TypeMapping Interval = new NpgsqlIntervalTypeMapping();
    private static readonly TypeMapping Xid = new NpgsqlXidTypeMapping();

    private NpgsqlTypeMappingSource()
    {
    }

    protected override TypeMapping? FindMappingCore(in TypeMappingInfo info)
    {
        var mapping = FindDefault(info);
        if (mapping is not null && info.StoreTypeName is { } storeType)
        {
            mapping = mapping.WithFacets(storeType: storeType);
        }

        return mapping;
    }

    private TypeMapping? FindDefault(in TypeMappingInfo info)
    {
        var type = info.ClrType;
        if (type == typeof(bool)) return Bool;
        if (type == typeof(short)) return Short;
        if (type == typeof(int)) return Int;
        if (type == typeof(long)) return Long;
        if (type == typeof(float)) return Float;
        if (type == typeof(double)) return Double;
        if (type == typeof(Guid)) return Guid;
        if (type == typeof(byte[])) return Bytea;
        if (type == typeof(DateTime)) return DateTime;
        if (type == typeof(DateTimeOffset)) return DateTimeOffset;
        if (type == typeof(DateOnly)) return DateOnly;
        if (type == typeof(TimeOnly)) return TimeOnly;
        if (type == typeof(TimeSpan)) return Interval;

        if (type == typeof(uint))
        {
            // The xmin row version (CON-1) is an xid; other uint values are stored as bigint.
            return info.IsRowVersion ? Xid : MapThrough(info, typeof(long));
        }

        if (type == typeof(decimal))
        {
            return info.Precision is { } precision
                ? new DecimalTypeMapping($"numeric({precision},{info.Scale ?? 0})", precision: precision, scale: info.Scale ?? 0)
                : new DecimalTypeMapping("numeric");
        }

        if (type == typeof(string))
        {
            return info.Size is { } size ? new NpgsqlStringTypeMapping($"character varying({size})", size) : Text;
        }

        // Types PostgreSQL has no native column type for are stored through a wider type (MAP-9).
        if (type == typeof(byte)) return MapThrough(info, typeof(short));
        if (type == typeof(sbyte)) return MapThrough(info, typeof(short));
        if (type == typeof(ushort)) return MapThrough(info, typeof(int));
        if (type == typeof(ulong)) return MapThrough(info with { Precision = 20, Scale = 0 }, typeof(decimal));
        if (type == typeof(char)) return MapThrough(info with { Size = 1 }, typeof(string));

        return null;
    }
}

/// <summary>
/// PostgreSQL strings. Values are sent as parameters (S-5); the literals still rendered (LIKE pattern pieces, enum names
/// stored as strings, <c>ToQueryString</c>) are safe whatever <c>standard_conforming_strings</c> is: a string holding a
/// backslash is written as an escape string <c>E'...'</c> with the backslashes doubled, so it is never read as an escape.
/// </summary>
[Experimental("EFMICRO001")]
internal sealed class NpgsqlStringTypeMapping : StringTypeMapping
{
    public NpgsqlStringTypeMapping(string storeType, int? size = null)
        : base(storeType, size: size, unicode: true)
    {
    }

    private NpgsqlStringTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlStringTypeMapping(parameters);

    protected override string GenerateNonNullSqlLiteral(object value) => Quote((string)value);

    /// <summary>A PostgreSQL string literal with the same value under either <c>standard_conforming_strings</c> setting.</summary>
    internal static string Quote(string value)
        => value.Contains('\\', StringComparison.Ordinal)
            ? "E'" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal) + "'"
            : "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}

[Experimental("EFMICRO001")]
internal sealed class NpgsqlGuidTypeMapping : GuidTypeMapping
{
    public NpgsqlGuidTypeMapping()
        : base("uuid")
    {
    }

    private NpgsqlGuidTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlGuidTypeMapping(parameters);

    protected override string GenerateNonNullSqlLiteral(object value) => $"'{(Guid)value}'::uuid";
}

[Experimental("EFMICRO001")]
internal sealed class NpgsqlByteArrayTypeMapping : ByteArrayTypeMapping
{
    public NpgsqlByteArrayTypeMapping()
        : base("bytea")
    {
    }

    private NpgsqlByteArrayTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlByteArrayTypeMapping(parameters);

    /// <summary>An escape string, so the <c>\x</c> prefix means the same whatever <c>standard_conforming_strings</c> is.</summary>
    protected override string GenerateNonNullSqlLiteral(object value) => $"E'\\\\x{Convert.ToHexString((byte[])value)}'::bytea";
}

/// <summary>
/// <c>timestamp with time zone</c> stores an instant, and Npgsql writes only UTC <see cref="DateTime"/> values (D-23):
/// UTC values are sent as they are, Local values as the same instant in UTC, and Unspecified values are refused with
/// <see cref="InvalidOperationException"/> (the instant is ambiguous). The rule applies to every path that sends a value:
/// parameters, list <c>Contains</c> arrays, literals, writes and <c>ToQueryString</c>. Values read back have Kind=Utc.
/// </summary>
[Experimental("EFMICRO001")]
internal sealed class NpgsqlDateTimeTypeMapping : DateTimeTypeMapping
{
    public NpgsqlDateTimeTypeMapping()
        : base("timestamp with time zone", System.Data.DbType.DateTime)
    {
    }

    private NpgsqlDateTimeTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlDateTimeTypeMapping(parameters);

    protected override void ConfigureParameter(DbParameter parameter)
    {
        if (parameter is NpgsqlParameter npgsqlParameter)
        {
            npgsqlParameter.NpgsqlDbType = NpgsqlDbType.TimestampTz;
        }
    }

    protected override object NormalizeProviderValue(object providerValue)
        => providerValue is DateTime dateTime ? ToUtc(dateTime, StoreType) : providerValue;

    /// <summary>UTC as is, Local converted to UTC, Unspecified refused.</summary>
    internal static DateTime ToUtc(DateTime value, string storeType)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => throw new InvalidOperationException(
                $"EF Micro: a DateTime with Kind=Unspecified cannot be sent to PostgreSQL's '{storeType}' type, which stores an instant: only UTC values "
                + "(and Local values, which are converted to UTC) are supported. Use DateTime.SpecifyKind(value, DateTimeKind.Utc) or value.ToUniversalTime(), "
                + "or map the property to 'timestamp without time zone' (HasColumnType) to store local date-times."),
        };

    protected override string GenerateNonNullSqlLiteral(object value)
        => $"TIMESTAMPTZ '{((DateTime)value).ToString("yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture)}Z'";
}

[Experimental("EFMICRO001")]
internal sealed class NpgsqlDateTimeOffsetTypeMapping : DateTimeOffsetTypeMapping
{
    public NpgsqlDateTimeOffsetTypeMapping()
        : base("timestamp with time zone")
    {
    }

    private NpgsqlDateTimeOffsetTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlDateTimeOffsetTypeMapping(parameters);

    protected override void ConfigureParameter(DbParameter parameter)
    {
        if (parameter is NpgsqlParameter npgsqlParameter)
        {
            npgsqlParameter.NpgsqlDbType = NpgsqlDbType.TimestampTz;
        }
    }

    /// <summary>
    /// <c>timestamptz</c> stores an instant, and Npgsql only accepts offset 0: values with another offset are sent as the
    /// same instant in UTC, so comparisons and writes keep their meaning (values read back have offset 0).
    /// </summary>
    protected override object NormalizeProviderValue(object providerValue)
        => providerValue is DateTimeOffset { Offset.Ticks: not 0 } value ? value.ToUniversalTime() : providerValue;

    protected override string GenerateNonNullSqlLiteral(object value)
        => $"TIMESTAMPTZ '{((DateTimeOffset)value).ToString("yyyy-MM-dd HH:mm:ss.FFFFFFzzz", CultureInfo.InvariantCulture)}'";
}

[Experimental("EFMICRO001")]
internal sealed class NpgsqlDateOnlyTypeMapping : DateOnlyTypeMapping
{
    public NpgsqlDateOnlyTypeMapping()
        : base("date")
    {
    }

    private NpgsqlDateOnlyTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlDateOnlyTypeMapping(parameters);

    protected override string GenerateNonNullSqlLiteral(object value) => $"DATE '{((DateOnly)value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}'";
}

[Experimental("EFMICRO001")]
internal sealed class NpgsqlTimeOnlyTypeMapping : TimeOnlyTypeMapping
{
    public NpgsqlTimeOnlyTypeMapping()
        : base("time without time zone")
    {
    }

    private NpgsqlTimeOnlyTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlTimeOnlyTypeMapping(parameters);

    protected override string GenerateNonNullSqlLiteral(object value) => $"TIME '{((TimeOnly)value).ToString("HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture)}'";
}

[Experimental("EFMICRO001")]
internal sealed class NpgsqlIntervalTypeMapping : TimeSpanTypeMapping
{
    public NpgsqlIntervalTypeMapping()
        : base("interval", dbType: null)
    {
    }

    private NpgsqlIntervalTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlIntervalTypeMapping(parameters);

    protected override void ConfigureParameter(DbParameter parameter)
    {
        if (parameter is NpgsqlParameter npgsqlParameter)
        {
            npgsqlParameter.NpgsqlDbType = NpgsqlDbType.Interval;
        }
    }

    /// <summary>
    /// <c>INTERVAL '1 days 06:00:00'</c>, <c>INTERVAL '-1 days -06:00:00.5'</c>: days and time fields as Npgsql sends a
    /// <see cref="TimeSpan"/> parameter, each with the span's sign, and microseconds (PostgreSQL's precision; smaller
    /// ticks are truncated like Npgsql does). The .NET <c>"c"</c> format (<c>1.06:00:00</c>) reads as 1.06 seconds (S-6).
    /// </summary>
    protected override string GenerateNonNullSqlLiteral(object value) => $"INTERVAL '{FormatInterval((TimeSpan)value)}'";

    internal static string FormatInterval(TimeSpan value)
    {
        var sign = value < TimeSpan.Zero ? "-" : string.Empty;
        var days = Math.Abs((long)value.Days);
        var time = value.Ticks % TimeSpan.TicksPerDay;
        var magnitude = Math.Abs(time);
        var hours = magnitude / TimeSpan.TicksPerHour;
        var minutes = magnitude / TimeSpan.TicksPerMinute % 60;
        var seconds = magnitude / TimeSpan.TicksPerSecond % 60;
        var microseconds = magnitude % TimeSpan.TicksPerSecond / TimeSpan.TicksPerMicrosecond;
        var builder = new System.Text.StringBuilder();
        if (days != 0)
        {
            builder.Append(sign).Append(days.ToString(CultureInfo.InvariantCulture)).Append(" days ");
        }

        builder.Append(time != 0 ? sign : string.Empty)
            .Append(hours.ToString("00", CultureInfo.InvariantCulture)).Append(':')
            .Append(minutes.ToString("00", CultureInfo.InvariantCulture)).Append(':')
            .Append(seconds.ToString("00", CultureInfo.InvariantCulture));
        if (microseconds != 0)
        {
            builder.Append('.').Append(microseconds.ToString("000000", CultureInfo.InvariantCulture).TrimEnd('0'));
        }

        return builder.ToString();
    }
}

/// <summary>The <c>xid</c> type of the <c>xmin</c> row version (CON-1).</summary>
[Experimental("EFMICRO001")]
internal sealed class NpgsqlXidTypeMapping : TypeMapping
{
    public NpgsqlXidTypeMapping()
        : base(new TypeMappingParameters(typeof(uint), "xid"))
    {
    }

    private NpgsqlXidTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlXidTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetFieldValue<uint>(ordinal);

    protected override void ConfigureParameter(DbParameter parameter)
    {
        if (parameter is NpgsqlParameter npgsqlParameter)
        {
            npgsqlParameter.NpgsqlDbType = NpgsqlDbType.Xid;
        }
    }

    protected override string GenerateNonNullSqlLiteral(object value) => $"'{((uint)value).ToString(CultureInfo.InvariantCulture)}'::xid";
}
