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

    // Created on first use, so a model JIT-compiles only the mapping classes it uses (cold start, PRD §9). Each is a single
    // instance: a racing thread gets the published one.
    private static TypeMapping? s_bool;
    private static TypeMapping? s_short;
    private static TypeMapping? s_int;
    private static TypeMapping? s_long;
    private static TypeMapping? s_float;
    private static TypeMapping? s_double;
    private static TypeMapping? s_text;
    private static TypeMapping? s_guid;
    private static TypeMapping? s_bytea;
    private static TypeMapping? s_dateTime;
    private static TypeMapping? s_dateTimeOffset;
    private static TypeMapping? s_dateOnly;
    private static TypeMapping? s_timeOnly;
    private static TypeMapping? s_interval;
    private static TypeMapping? s_xid;

    private static TypeMapping Bool => s_bool ?? Interlocked.CompareExchange(ref s_bool, new BoolTypeMapping("boolean"), null) ?? s_bool!;

    private static TypeMapping Short => s_short ?? Interlocked.CompareExchange(ref s_short, new ShortTypeMapping("smallint"), null) ?? s_short!;

    private static TypeMapping Int => s_int ?? Interlocked.CompareExchange(ref s_int, new IntTypeMapping("integer"), null) ?? s_int!;

    private static TypeMapping Long => s_long ?? Interlocked.CompareExchange(ref s_long, new LongTypeMapping("bigint"), null) ?? s_long!;

    private static TypeMapping Float => s_float ?? Interlocked.CompareExchange(ref s_float, new FloatTypeMapping("real"), null) ?? s_float!;

    private static TypeMapping Double => s_double ?? Interlocked.CompareExchange(ref s_double, new DoubleTypeMapping("double precision"), null) ?? s_double!;

    private static TypeMapping Text => s_text ?? Interlocked.CompareExchange(ref s_text, new NpgsqlStringTypeMapping("text"), null) ?? s_text!;

    private static TypeMapping Guid => s_guid ?? Interlocked.CompareExchange(ref s_guid, new NpgsqlGuidTypeMapping(), null) ?? s_guid!;

    private static TypeMapping Bytea => s_bytea ?? Interlocked.CompareExchange(ref s_bytea, new NpgsqlByteArrayTypeMapping(), null) ?? s_bytea!;

    private static TypeMapping DateTime => s_dateTime ?? Interlocked.CompareExchange(ref s_dateTime, new NpgsqlDateTimeTypeMapping(), null) ?? s_dateTime!;

    private static TypeMapping DateTimeOffset => s_dateTimeOffset ?? Interlocked.CompareExchange(ref s_dateTimeOffset, new NpgsqlDateTimeOffsetTypeMapping(), null) ?? s_dateTimeOffset!;

    private static TypeMapping DateOnly => s_dateOnly ?? Interlocked.CompareExchange(ref s_dateOnly, new NpgsqlDateOnlyTypeMapping(), null) ?? s_dateOnly!;

    private static TypeMapping TimeOnly => s_timeOnly ?? Interlocked.CompareExchange(ref s_timeOnly, new NpgsqlTimeOnlyTypeMapping(), null) ?? s_timeOnly!;

    private static TypeMapping Interval => s_interval ?? Interlocked.CompareExchange(ref s_interval, new NpgsqlIntervalTypeMapping(), null) ?? s_interval!;

    private static TypeMapping Xid => s_xid ?? Interlocked.CompareExchange(ref s_xid, new NpgsqlXidTypeMapping(), null) ?? s_xid!;

    private NpgsqlTypeMappingSource()
    {
    }

    /// <summary>
    /// A configured store type (<c>HasColumnType</c>, <c>[Column(TypeName)]</c>) selects the mapping and the parameter type
    /// (S-3). Strings: <c>text</c>, <c>varchar(n)</c>, <c>char(n)</c>, <c>citext</c>, <c>json</c>, <c>jsonb</c>, and any other
    /// name (a native enum, <c>uuid</c>, <c>inet</c>, ...) sent untyped so PostgreSQL reads the value as the column's type.
    /// <see cref="System.DateTime"/>: <c>timestamp with time zone</c>/<c>timestamptz</c>, <c>timestamp [without time zone]</c>,
    /// <c>date</c>. <see langword="decimal"/>: <c>numeric(p,s)</c>. Other names keep the CLR type's mapping under that name.
    /// </summary>
    protected override TypeMapping? FindMappingCore(in TypeMappingInfo info)
    {
        if (info.StoreTypeName is { } storeType)
        {
            var name = StoreTypeName.Parse(storeType);
            var type = info.ClrType;
            if (type == typeof(string))
            {
                return new NpgsqlStringTypeMapping(storeType, name.BaseName is "character varying" or "varchar" or "character" or "char" or "bpchar" ? name.Size : null);
            }

            if (type == typeof(DateTime) && NpgsqlDateTimeTypeMapping.KindOf(storeType) is not null)
            {
                return new NpgsqlDateTimeTypeMapping(storeType);
            }

            if (type == typeof(decimal) && name.BaseName is "numeric" or "decimal")
            {
                return new DecimalTypeMapping(storeType, precision: name.Size, scale: name.Size is null ? null : name.Scale ?? 0);
            }

            return FindDefault(info)?.WithFacets(storeType: storeType);
        }

        return FindDefault(info);
    }

    /// <summary>Whether values of <paramref name="mapping"/> are instants (<c>timestamp with time zone</c>).</summary>
    internal static bool IsTimestampTz(TypeMapping? mapping)
        => mapping is not null && StoreTypeName.Parse(mapping.StoreType).BaseName is "timestamp with time zone" or "timestamptz";

    /// <summary>Whether values of <paramref name="mapping"/> are dates without a time (<c>date</c>).</summary>
    internal static bool IsDate(TypeMapping? mapping) => mapping is not null && StoreTypeName.Parse(mapping.StoreType).BaseName is "date";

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
/// Parameters have the column's type (S-3): <c>varchar</c>, <c>char</c>, <c>json</c>, <c>jsonb</c>; for any other store
/// type (<c>citext</c>, a native enum, <c>uuid</c>, ...) they are sent untyped, so PostgreSQL reads the text as the column's
/// type (<c>citext</c> comparisons stay case-insensitive) without Npgsql having to know the type.
/// </summary>
[Experimental("EFMICRO001")]
internal sealed class NpgsqlStringTypeMapping : StringTypeMapping, INpgsqlTypedMapping
{
    public NpgsqlStringTypeMapping(string storeType, int? size = null)
        : this(new TypeMappingParameters(typeof(string), storeType, System.Data.DbType.String, size, IsUnicode: true))
    {
    }

    private NpgsqlStringTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
        => NpgsqlDbType = StoreTypeName.Parse(parameters.StoreType).BaseName switch
        {
            "text" => null,
            "character varying" or "varchar" => NpgsqlTypes.NpgsqlDbType.Varchar,
            "character" or "char" or "bpchar" => NpgsqlTypes.NpgsqlDbType.Char,
            "json" => NpgsqlTypes.NpgsqlDbType.Json,
            "jsonb" => NpgsqlTypes.NpgsqlDbType.Jsonb,
            "name" => NpgsqlTypes.NpgsqlDbType.Name,
            _ => NpgsqlTypes.NpgsqlDbType.Unknown,
        };

    /// <summary>The parameter type, <see langword="null"/> for <c>text</c> (Npgsql's default), <c>Unknown</c> for other store types.</summary>
    public NpgsqlDbType? NpgsqlDbType { get; }

    /// <summary>Whether values are sent untyped (store types Npgsql has no string type for).</summary>
    public bool IsUntyped => NpgsqlDbType == NpgsqlTypes.NpgsqlDbType.Unknown;

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlStringTypeMapping(parameters);

    protected override void ConfigureParameter(DbParameter parameter)
    {
        if (NpgsqlDbType is { } type && parameter is NpgsqlParameter npgsqlParameter)
        {
            npgsqlParameter.NpgsqlDbType = type;
        }
    }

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
/// <remarks>
/// With <c>HasColumnType</c> the same CLR type maps to a local date-time (S-3): <c>timestamp [without time zone]</c> takes
/// Unspecified and Local values as they are (the wall-clock time is stored, the session time zone plays no part) and
/// refuses UTC values (Npgsql would refuse them too); <c>date</c> takes any Kind and stores the date. Values read back
/// from both have Kind=Unspecified, so they can be written back unchanged.
/// </remarks>
[Experimental("EFMICRO001")]
internal sealed class NpgsqlDateTimeTypeMapping : DateTimeTypeMapping, INpgsqlTypedMapping
{
    private static NpgsqlDateTimeTypeMapping? s_anyKindTimestamp;

    private readonly bool _ignoresKind;

    public NpgsqlDateTimeTypeMapping(string storeType = "timestamp with time zone")
        : this(new TypeMappingParameters(typeof(DateTime), storeType, System.Data.DbType.DateTime))
    {
    }

    private NpgsqlDateTimeTypeMapping(TypeMappingParameters parameters, bool ignoresKind = false)
        : base(parameters)
    {
        NpgsqlDbType = KindOf(parameters.StoreType) ?? NpgsqlTypes.NpgsqlDbType.TimestampTz;
        _ignoresKind = ignoresKind;
    }

    /// <summary>
    /// The type of a time computed from a <c>date</c> column (<c>r.Day.AddHours(1)</c>): a <c>timestamp</c> that is
    /// compared with values of any Kind, as the column is.
    /// </summary>
    internal static NpgsqlDateTimeTypeMapping AnyKindTimestamp
        => s_anyKindTimestamp ?? Interlocked.CompareExchange(
               ref s_anyKindTimestamp,
               new NpgsqlDateTimeTypeMapping(new TypeMappingParameters(typeof(DateTime), "timestamp without time zone", System.Data.DbType.DateTime), ignoresKind: true),
               null)
           ?? s_anyKindTimestamp!;

    /// <summary><c>TimestampTz</c>, <c>Timestamp</c> or <c>Date</c>.</summary>
    public NpgsqlDbType? NpgsqlDbType { get; }

    /// <summary>The PostgreSQL type a DateTime store type holds, or <see langword="null"/> for other store types.</summary>
    internal static NpgsqlDbType? KindOf(string storeType)
        => StoreTypeName.Parse(storeType).BaseName switch
        {
            "timestamp with time zone" or "timestamptz" => NpgsqlTypes.NpgsqlDbType.TimestampTz,
            "timestamp without time zone" or "timestamp" => NpgsqlTypes.NpgsqlDbType.Timestamp,
            "date" => NpgsqlTypes.NpgsqlDbType.Date,
            _ => null,
        };

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlDateTimeTypeMapping(parameters, _ignoresKind);

    protected override void ConfigureParameter(DbParameter parameter)
    {
        if (parameter is NpgsqlParameter npgsqlParameter)
        {
            npgsqlParameter.NpgsqlDbType = NpgsqlDbType!.Value;
        }
    }

    protected override object NormalizeProviderValue(object providerValue)
        => providerValue is not DateTime dateTime
            ? providerValue
            : NpgsqlDbType switch
            {
                NpgsqlTypes.NpgsqlDbType.TimestampTz => ToUtc(dateTime, StoreType),
                NpgsqlTypes.NpgsqlDbType.Timestamp when _ignoresKind => DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified),
                NpgsqlTypes.NpgsqlDbType.Timestamp when dateTime.Kind == DateTimeKind.Utc => throw new InvalidOperationException(
                    $"EF Micro: a DateTime with Kind=Utc cannot be sent to PostgreSQL's '{StoreType}' type, which stores a local date and time without a time zone. "
                    + "Use DateTime.SpecifyKind(value, DateTimeKind.Unspecified) to store the UTC wall-clock time, or value.ToLocalTime(), "
                    + "or map the property to 'timestamp with time zone' to store instants."),
                _ => dateTime,
            };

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
    {
        var dateTime = (DateTime)value;
        var infinity = NpgsqlInfinity.Literal(dateTime == DateTime.MinValue, dateTime == DateTime.MaxValue);
        return NpgsqlDbType switch
        {
            NpgsqlTypes.NpgsqlDbType.Timestamp => $"TIMESTAMP '{infinity ?? dateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture)}'",
            NpgsqlTypes.NpgsqlDbType.Date => $"DATE '{infinity ?? dateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}'",
            _ => $"TIMESTAMPTZ '{infinity ?? dateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture) + "Z"}'",
        };
    }
}

/// <summary>
/// Npgsql sends <c>MinValue</c>/<c>MaxValue</c> of <see cref="DateTime"/>, <see cref="DateTimeOffset"/> and
/// <see cref="DateOnly"/> as <c>-infinity</c>/<c>infinity</c> (and reads them back), unless the
/// <c>Npgsql.DisableDateTimeInfinityConversions</c> switch is set. Literals follow the same rule, so a literal and a
/// parameter of the same value compare equal, as in EF Core's provider.
/// </summary>
internal static class NpgsqlInfinity
{
    private static readonly bool Enabled =
        !(AppContext.TryGetSwitch("Npgsql.DisableDateTimeInfinityConversions", out var disabled) && disabled);

    /// <summary><c>-infinity</c>, <c>infinity</c>, or <see langword="null"/> for a finite value.</summary>
    public static string? Literal(bool isMinValue, bool isMaxValue)
        => !Enabled ? null : isMinValue ? "-infinity" : isMaxValue ? "infinity" : null;
}

/// <summary>A PostgreSQL mapping whose parameters (and array parameters) have an explicit type.</summary>
internal interface INpgsqlTypedMapping
{
    /// <summary>The element type, <see langword="null"/> to let Npgsql infer it from the CLR type.</summary>
    NpgsqlDbType? NpgsqlDbType { get; }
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
    {
        var dateTimeOffset = (DateTimeOffset)value;
        return $"TIMESTAMPTZ '{NpgsqlInfinity.Literal(dateTimeOffset == DateTimeOffset.MinValue, dateTimeOffset == DateTimeOffset.MaxValue)
                               ?? dateTimeOffset.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFzzz", CultureInfo.InvariantCulture)}'";
    }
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

    protected override string GenerateNonNullSqlLiteral(object value)
        => $"DATE '{NpgsqlInfinity.Literal((DateOnly)value == DateOnly.MinValue, (DateOnly)value == DateOnly.MaxValue) ?? ((DateOnly)value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}'";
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
internal sealed class NpgsqlXidTypeMapping : TypeMapping, INpgsqlTypedMapping
{
    public NpgsqlXidTypeMapping()
        : base(new TypeMappingParameters(typeof(uint), "xid"))
    {
    }

    private NpgsqlXidTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    public NpgsqlDbType? NpgsqlDbType => NpgsqlTypes.NpgsqlDbType.Xid;

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new NpgsqlXidTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetFieldValue<uint>(ordinal);

    protected override void ConfigureParameter(DbParameter parameter)
    {
        if (parameter is NpgsqlParameter npgsqlParameter)
        {
            npgsqlParameter.NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Xid;
        }
    }

    protected override string GenerateNonNullSqlLiteral(object value) => $"'{((uint)value).ToString(CultureInfo.InvariantCulture)}'::xid";
}
