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

    /// <summary>
    /// A configured store type (<c>HasColumnType</c>, <c>[Column(TypeName)]</c>) selects the mapping, with its facets (S-3):
    /// <c>decimal(p,s)</c>/<c>numeric(p,s)</c>/<c>money</c>/<c>smallmoney</c>, <c>varchar(n)</c>/<c>char(n)</c>/<c>nvarchar(n)</c>/
    /// <c>nchar(n)</c>/<c>text</c>/<c>ntext</c>, <c>datetime</c>/<c>smalldatetime</c>/<c>datetime2(n)</c>/<c>date</c>,
    /// <c>varbinary(n)</c>/<c>binary(n)</c>. Other names keep the CLR type's mapping (and its parameter type) under that name.
    /// </summary>
    protected override TypeMapping? FindMappingCore(in TypeMappingInfo info)
    {
        if (info.StoreTypeName is { } storeType)
        {
            return FindByStoreType(info.ClrType, storeType, StoreTypeName.Parse(storeType)) ?? FindDefault(info)?.WithFacets(storeType: storeType);
        }

        return FindDefault(info);
    }

    private static TypeMapping? FindByStoreType(Type type, string storeType, StoreTypeName name)
    {
        if (type == typeof(decimal))
        {
            return name.BaseName switch
            {
                // T-SQL's decimal without facets is decimal(18,0).
                "decimal" or "numeric" or "dec" => new SqlServerDecimalTypeMapping(storeType, name.Size ?? 18, name.Scale ?? 0),
                "money" => new SqlServerDecimalTypeMapping(storeType, 19, 4),
                "smallmoney" => new SqlServerDecimalTypeMapping(storeType, 10, 4),
                _ => null,
            };
        }

        if (type == typeof(string))
        {
            return name.BaseName switch
            {
                "nvarchar" or "national character varying" or "national char varying" => String(storeType, name, unicode: true, fixedLength: false),
                "varchar" or "character varying" or "char varying" => String(storeType, name, unicode: false, fixedLength: false),
                "nchar" or "national character" or "national char" => String(storeType, name, unicode: true, fixedLength: true),
                "char" or "character" => String(storeType, name, unicode: false, fixedLength: true),
                "ntext" => new SqlServerStringTypeMapping(storeType, unicode: true, size: null),
                "text" => new SqlServerStringTypeMapping(storeType, unicode: false, size: null),
                _ => null,
            };
        }

        if (type == typeof(DateTime))
        {
            return name.BaseName is "datetime2" or "datetime" or "smalldatetime" or "date" ? new SqlServerDateTimeTypeMapping(storeType) : null;
        }

        if (type == typeof(byte[]))
        {
            return name.BaseName switch
            {
                "varbinary" or "binary varying" => name.IsMax || name.Size > 8000
                    ? new SqlServerByteArrayTypeMapping(storeType)
                    : new SqlServerByteArrayTypeMapping(storeType, name.Size ?? 1),
                "binary" => new SqlServerByteArrayTypeMapping(storeType, name.Size ?? 1, fixedLength: true),
                "image" => new SqlServerByteArrayTypeMapping(storeType),
                _ => null,
            };
        }

        return null;
    }

    /// <summary>A character type: <c>(n)</c> is its length (1 when omitted), <c>(max)</c> has none.</summary>
    private static SqlServerStringTypeMapping String(string storeType, StoreTypeName name, bool unicode, bool fixedLength)
        => new(storeType, unicode, name.IsMax || name.Size > (unicode ? 4000 : 8000) ? null : name.Size ?? 1, fixedLength);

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
internal sealed class SqlServerStringTypeMapping : StringTypeMapping, ISqlServerDeclaredType
{
    public SqlServerStringTypeMapping(string storeType, bool unicode, int? size, bool fixedLength = false)
        : base(
            storeType,
            (unicode, fixedLength) switch
            {
                (true, false) => System.Data.DbType.String,
                (true, true) => System.Data.DbType.StringFixedLength,
                (false, false) => System.Data.DbType.AnsiString,
                (false, true) => System.Data.DbType.AnsiStringFixedLength,
            },
            size,
            unicode: unicode,
            fixedLength: fixedLength)
    {
    }

    private SqlServerStringTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    private SqlServerStringTypeMapping? _variableLength;

    /// <summary>
    /// <c>varchar(n)</c> for <c>char(n)</c>, <c>nvarchar(n)</c> for <c>nchar(n)</c>, and otherwise this mapping. SQL Server pads
    /// a fixed-length value with blanks, which <c>=</c> ignores but <c>LIKE</c>, <c>+</c> and the string functions do not.
    /// </summary>
    internal SqlServerStringTypeMapping VariableLength
        => !IsFixedLength
            ? this
            : _variableLength ??= new SqlServerStringTypeMapping(Parameters with
            {
                StoreType = $"{(IsUnicode ? "nvarchar" : "varchar")}({Size?.ToString(CultureInfo.InvariantCulture) ?? "max"})",
                DbType = IsUnicode ? System.Data.DbType.String : System.Data.DbType.AnsiString,
                IsFixedLength = false,
            });

    protected override string UnicodePrefix => "N";

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new SqlServerStringTypeMapping(parameters);

    /// <summary>Sizes parameters like EF Core so query plans are reused: the column size, or 4000/8000, or max.</summary>
    protected override void ConfigureParameter(DbParameter parameter)
    {
        var value = parameter.Value as string;
        parameter.Size = ParameterSize(value);
        if (IsFixedLength && value?.Length > Size)
        {
            // Not char(8000): it would be padded to 8,000 characters.
            parameter.DbType = VariableLength.DbType!.Value;
        }
    }

    private int ParameterSize(string? value)
    {
        var length = value?.Length ?? 0;
        var limit = IsUnicode ? 4000 : 8000;
        return Size is { } size && length <= size ? size : length <= limit ? limit : -1;
    }

    /// <summary>
    /// The type of the parameter sent for <paramref name="providerValue"/>: <c>nvarchar</c>/<c>varchar</c> (or
    /// <c>nchar</c>/<c>char</c>) with the parameter's size; <c>text</c>/<c>ntext</c> columns get <c>varchar</c>/<c>nvarchar</c>.
    /// </summary>
    public string DeclaredStoreType(object? providerValue)
    {
        var value = providerValue as string;
        var size = ParameterSize(value);
        var baseName = (IsUnicode ? "n" : "") + (IsFixedLength && !(value?.Length > Size) ? "char" : "varchar");
        return $"{baseName}({(size < 0 ? "max" : size.ToString(CultureInfo.InvariantCulture))})";
    }
}

/// <summary>A SQL Server mapping whose parameters are not always sent with its store type (S-3: ToQueryString declares what is sent).</summary>
internal interface ISqlServerDeclaredType
{
    string DeclaredStoreType(object? providerValue);
}

[Experimental("EFMICRO001")]
internal sealed class SqlServerByteArrayTypeMapping : ByteArrayTypeMapping, ISqlServerDeclaredType
{
    public SqlServerByteArrayTypeMapping(string storeType, int? size = null, bool fixedLength = false)
        : base(storeType, System.Data.DbType.Binary, size, fixedLength: fixedLength)
    {
    }

    private SqlServerByteArrayTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new SqlServerByteArrayTypeMapping(parameters);

    protected override void ConfigureParameter(DbParameter parameter)
    {
        parameter.Size = ParameterSize(parameter.Value as byte[]);
        if (IsFixedLength && parameter is SqlParameter sqlParameter)
        {
            sqlParameter.SqlDbType = SqlDbType.Binary;
        }
    }

    private int ParameterSize(byte[]? value)
    {
        var length = value?.Length ?? 0;
        return Size is { } size && length <= size ? size : length <= 8000 ? 8000 : -1;
    }

    public string DeclaredStoreType(object? providerValue)
    {
        if (StoreType is "rowversion" or "timestamp")
        {
            return "binary(8)";
        }

        var size = ParameterSize(providerValue as byte[]);
        return $"{(IsFixedLength ? "binary" : "varbinary")}({(size < 0 ? "max" : size.ToString(CultureInfo.InvariantCulture))})";
    }
}

/// <summary>
/// <see cref="System.DateTime"/> in <c>datetime2</c> (the default), <c>datetime</c>, <c>smalldatetime</c> or <c>date</c>
/// (S-3). Parameters have the column's type, so <c>datetime</c> comparisons and writes keep SQL Server's datetime rounding
/// instead of comparing a <c>datetime2</c> value; <c>datetime2(n)</c> parameters keep 7 digits (no client-side rounding,
/// SQL Server rounds when writing). Literals use the type's format (<c>datetime</c> takes at most 3 fractional digits).
/// </summary>
[Experimental("EFMICRO001")]
internal sealed class SqlServerDateTimeTypeMapping : DateTimeTypeMapping, ISqlServerDeclaredType
{
    private readonly SqlDbType _sqlDbType;

    public SqlServerDateTimeTypeMapping(string storeType)
        : this(new TypeMappingParameters(typeof(System.DateTime), storeType, DbTypeFor(SqlDbTypeFor(storeType))))
    {
    }

    private SqlServerDateTimeTypeMapping(TypeMappingParameters parameters, SqlDbType? sentAs = null)
        : base(parameters)
        => _sqlDbType = sentAs ?? SqlDbTypeFor(parameters.StoreType);

    /// <summary>
    /// The type of <c>x.Date</c> (<c>CONVERT(date, x)</c>): a <c>date</c> in SQL, but the values it is compared with keep
    /// their time, as in C#. The values of a <c>date</c> column are sent as <c>date</c>.
    /// </summary>
    internal static readonly SqlServerDateTimeTypeMapping DatePart
        = new(new TypeMappingParameters(typeof(System.DateTime), "date", System.Data.DbType.DateTime2), sentAs: SqlDbType.DateTime2);

    protected override TypeMapping Clone(TypeMappingParameters parameters)
        => new SqlServerDateTimeTypeMapping(parameters, parameters.StoreType == StoreType ? _sqlDbType : null);

    /// <summary><c>datetime</c> or <c>smalldatetime</c>, whose conversion from text takes at most 3 fractional digits.</summary>
    internal bool IsLegacyType => _sqlDbType is SqlDbType.DateTime or SqlDbType.SmallDateTime;

    protected override string DateTimeFormat => _sqlDbType switch
    {
        SqlDbType.DateTime => "yyyy-MM-dd'T'HH:mm:ss.fff",
        SqlDbType.SmallDateTime => "yyyy-MM-dd'T'HH:mm:ss",
        SqlDbType.Date => "yyyy-MM-dd",
        _ => base.DateTimeFormat,
    };

    private static SqlDbType SqlDbTypeFor(string storeType)
        => StoreTypeName.Parse(storeType).BaseName switch
        {
            "datetime" => SqlDbType.DateTime,
            "smalldatetime" => SqlDbType.SmallDateTime,
            "date" => SqlDbType.Date,
            _ => SqlDbType.DateTime2,
        };

    private static DbType DbTypeFor(SqlDbType type)
        => type switch
        {
            SqlDbType.DateTime or SqlDbType.SmallDateTime => System.Data.DbType.DateTime,
            SqlDbType.Date => System.Data.DbType.Date,
            _ => System.Data.DbType.DateTime2,
        };

    protected override void ConfigureParameter(DbParameter parameter)
    {
        if (parameter is SqlParameter sqlParameter)
        {
            sqlParameter.SqlDbType = _sqlDbType;
        }
    }

    public string DeclaredStoreType(object? providerValue) => _sqlDbType.ToString().ToLowerInvariant();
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
