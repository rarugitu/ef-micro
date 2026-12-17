using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.SqlServer.Storage;

/// <summary>SQL Server type mappings for every MAP-9 type.</summary>
[Experimental("EFMICRO001")]
public sealed class SqlServerTypeMappingSource : TypeMappingSource
{
    public static readonly SqlServerTypeMappingSource Instance = new();

    private static readonly TypeMapping Bool = new SqlServerBoolTypeMapping();
    private static readonly TypeMapping Byte = new ByteTypeMapping("tinyint");
    private static readonly TypeMapping Short = new ShortTypeMapping("smallint");
    private static readonly TypeMapping Int = new IntTypeMapping("int");
    private static readonly TypeMapping Long = new LongTypeMapping("bigint");
    private static readonly TypeMapping Float = new FloatTypeMapping("real");
    private static readonly TypeMapping Double = new SqlServerDoubleTypeMapping();
    private static readonly TypeMapping Guid = new GuidTypeMapping("uniqueidentifier");
    private static readonly TypeMapping DateTime = new SqlServerDateTimeTypeMapping("datetime2");
    private static readonly TypeMapping DateTimeOffset = new DateTimeOffsetTypeMapping("datetimeoffset");
    private static readonly TypeMapping DateOnly = new DateOnlyTypeMapping("date");
    private static readonly TypeMapping TimeOnly = new TimeOnlyTypeMapping("time");
    private static readonly TypeMapping TimeSpan = new SqlServerTimeSpanTypeMapping();
    private static readonly TypeMapping RowVersion = new SqlServerByteArrayTypeMapping("rowversion", size: 8);

    private SqlServerTypeMappingSource()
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
        if (type == typeof(byte)) return Byte;
        if (type == typeof(short)) return Short;
        if (type == typeof(int)) return Int;
        if (type == typeof(long)) return Long;
        if (type == typeof(float)) return Float;
        if (type == typeof(double)) return Double;
        if (type == typeof(Guid)) return Guid;
        if (type == typeof(DateTime)) return DateTime;
        if (type == typeof(DateTimeOffset)) return DateTimeOffset;
        if (type == typeof(DateOnly)) return DateOnly;
        if (type == typeof(TimeOnly)) return TimeOnly;
        if (type == typeof(TimeSpan)) return TimeSpan;

        if (type == typeof(decimal))
        {
            var precision = info.Precision ?? 18;
            var scale = info.Scale ?? (info.Precision is null ? 2 : 0);
            return new SqlServerDecimalTypeMapping($"decimal({precision},{scale})", precision, scale);
        }

        if (type == typeof(string))
        {
            var unicode = info.IsUnicode ?? true;
            var size = info.Size ?? (info.IsKey ? (unicode ? 450 : 900) : null);
            var baseName = unicode ? "nvarchar" : "varchar";
            var limit = unicode ? 4000 : 8000;
            var storeType = size is { } s && s <= limit ? $"{baseName}({s})" : $"{baseName}(max)";
            return new SqlServerStringTypeMapping(storeType, unicode, size is { } n && n <= limit ? n : null);
        }

        if (type == typeof(byte[]))
        {
            if (info.IsRowVersion)
            {
                return RowVersion;
            }

            var size = info.Size ?? (info.IsKey ? 900 : null);
            return size is { } s && s <= 8000
                ? new SqlServerByteArrayTypeMapping($"varbinary({s})", s)
                : new SqlServerByteArrayTypeMapping("varbinary(max)");
        }

        // Types SQL Server has no native column type for are stored through a wider type (MAP-9).
        if (type == typeof(sbyte)) return MapThrough(info, typeof(short));
        if (type == typeof(ushort)) return MapThrough(info, typeof(int));
        if (type == typeof(uint)) return MapThrough(info, typeof(long));
        if (type == typeof(ulong)) return MapThrough(info with { Precision = 20, Scale = 0 }, typeof(decimal));
        if (type == typeof(char)) return MapThrough(info with { Size = 1 }, typeof(string));

        return null;
    }
}

[Experimental("EFMICRO001")]
internal sealed class SqlServerBoolTypeMapping : BoolTypeMapping
{
    public SqlServerBoolTypeMapping()
        : base("bit")
    {
    }

    private SqlServerBoolTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new SqlServerBoolTypeMapping(parameters);

    protected override string GenerateNonNullSqlLiteral(object value) => (bool)value ? "CAST(1 AS bit)" : "CAST(0 AS bit)";
}

[Experimental("EFMICRO001")]
internal sealed class SqlServerDoubleTypeMapping : DoubleTypeMapping
{
    public SqlServerDoubleTypeMapping()
        : base("float")
    {
    }

    private SqlServerDoubleTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new SqlServerDoubleTypeMapping(parameters);

    protected override string FormatDouble(double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('E', StringComparison.Ordinal) || text.Contains("Infinity", StringComparison.Ordinal) || text == "NaN" ? text : text + "E0";
    }
}

[Experimental("EFMICRO001")]
internal sealed class SqlServerDecimalTypeMapping : DecimalTypeMapping
{
    public SqlServerDecimalTypeMapping(string storeType, int precision, int scale)
        : base(storeType, precision: precision, scale: scale)
    {
    }

    private SqlServerDecimalTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new SqlServerDecimalTypeMapping(parameters);

    /// <summary>
    /// The mapping's precision and scale, widened so the value keeps every digit (S-3): SqlClient truncates a value to
    /// the parameter's scale (1.23456 sent as decimal(18,2) is 1.23), which silently changed comparisons, arithmetic and
    /// writes. Values within the mapping's facets keep the column's type, so their plans are reused; a value with more
    /// digits is compared exactly, and SQL Server rounds it to the column's scale when it is written.
    /// </summary>
    protected override void ConfigureParameter(DbParameter parameter)
    {
        if (parameter.Value is decimal value)
        {
            var (precision, scale) = ParameterFacets(value);
            parameter.Precision = precision;
            parameter.Scale = scale;
        }
    }

    /// <summary>The precision and scale a parameter holding <paramref name="value"/> is sent with (and declared with in ToQueryString).</summary>
    internal (byte Precision, byte Scale) ParameterFacets(decimal value)
    {
        // Trailing zeros carry no digits: 1.2300m needs scale 2.
        var normalized = value / 1.0000000000000000000000000000m;
        var integerDigits = decimal.Truncate(Math.Abs(normalized)).ToString(CultureInfo.InvariantCulture).Length;
        var scale = Math.Max(Scale ?? 0, normalized.Scale);
        var precision = Math.Min(38, Math.Max(Precision ?? 18, integerDigits + scale));
        return ((byte)precision, (byte)Math.Min(scale, precision));
    }
}

[Experimental("EFMICRO001")]
internal sealed class SqlServerStringTypeMapping : StringTypeMapping
{
    public SqlServerStringTypeMapping(string storeType, bool unicode, int? size)
        : base(storeType, unicode ? System.Data.DbType.String : System.Data.DbType.AnsiString, size, unicode: unicode)
    {
    }

    private SqlServerStringTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override string UnicodePrefix => "N";

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new SqlServerStringTypeMapping(parameters);

    /// <summary>Sizes parameters like EF Core so query plans are reused: the column size, or 4000/8000, or max.</summary>
    protected override void ConfigureParameter(DbParameter parameter)
    {
        var length = parameter.Value is string s ? s.Length : 0;
        var limit = IsUnicode ? 4000 : 8000;
        parameter.Size = Size is { } size && length <= size ? size : length <= limit ? limit : -1;
    }
}

[Experimental("EFMICRO001")]
internal sealed class SqlServerByteArrayTypeMapping : ByteArrayTypeMapping
{
    public SqlServerByteArrayTypeMapping(string storeType, int? size = null)
        : base(storeType, System.Data.DbType.Binary, size)
    {
    }

    private SqlServerByteArrayTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new SqlServerByteArrayTypeMapping(parameters);

    protected override void ConfigureParameter(DbParameter parameter)
    {
        var length = parameter.Value is byte[] bytes ? bytes.Length : 0;
        parameter.Size = Size is { } size && length <= size ? size : length <= 8000 ? 8000 : -1;
    }
}

[Experimental("EFMICRO001")]
internal sealed class SqlServerDateTimeTypeMapping : DateTimeTypeMapping
{
    public SqlServerDateTimeTypeMapping(string storeType)
        : base(storeType, System.Data.DbType.DateTime2)
    {
    }

    private SqlServerDateTimeTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new SqlServerDateTimeTypeMapping(parameters);

    protected override void ConfigureParameter(DbParameter parameter)
    {
        if (parameter is SqlParameter sqlParameter)
        {
            sqlParameter.SqlDbType = SqlDbType.DateTime2;
        }
    }
}

/// <summary>
/// <c>time</c> holds 00:00:00 to 23:59:59.9999999: a <see cref="System.TimeSpan"/> of a day or more, or a negative one, has
/// no <c>time</c> value, so literals and parameters refuse it with a clear error rather than send a wrong value (S-6).
/// </summary>
[Experimental("EFMICRO001")]
internal sealed class SqlServerTimeSpanTypeMapping : TimeSpanTypeMapping
{
    public SqlServerTimeSpanTypeMapping()
        : base("time")
    {
    }

    private SqlServerTimeSpanTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new SqlServerTimeSpanTypeMapping(parameters);

    protected override object NormalizeProviderValue(object providerValue)
    {
        if (providerValue is System.TimeSpan value && (value < System.TimeSpan.Zero || value.Ticks >= System.TimeSpan.TicksPerDay))
        {
            throw new InvalidOperationException(
                $"EF Micro: a TimeSpan of {(value < System.TimeSpan.Zero ? "less than zero" : "24 hours or more")} cannot be sent to SQL Server's '{StoreType}' type, "
                + "which holds 00:00:00 to 23:59:59.9999999. Store longer or negative durations in another column type (for example ticks in a bigint, "
                + "with a value converter), or compare with a value in range.");
        }

        return providerValue;
    }

    protected override string GenerateNonNullSqlLiteral(object value)
        => "'" + System.TimeOnly.FromTimeSpan((System.TimeSpan)value).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + "'";
}
