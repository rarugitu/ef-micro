using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Rarugitu.EfMicro.Storage;

// Provider-neutral mappings for the MAP-9 types. Providers use them directly or subclass them
// to change literals or parameter configuration. Every subclass must override Clone.

[Experimental("EFMICRO001")]
public class BoolTypeMapping : TypeMapping
{
    public BoolTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Boolean, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(bool), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected BoolTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new BoolTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetBoolean(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => (bool)value ? "TRUE" : "FALSE";
}

[Experimental("EFMICRO001")]
public class ByteTypeMapping : TypeMapping
{
    public ByteTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Byte, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(byte), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected ByteTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new ByteTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetByte(ordinal);
}

[Experimental("EFMICRO001")]
public class ShortTypeMapping : TypeMapping
{
    public ShortTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Int16, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(short), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected ShortTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new ShortTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetInt16(ordinal);
}

[Experimental("EFMICRO001")]
public class IntTypeMapping : TypeMapping
{
    public IntTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Int32, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(int), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected IntTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new IntTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetInt32(ordinal);
}

[Experimental("EFMICRO001")]
public class LongTypeMapping : TypeMapping
{
    public LongTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Int64, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(long), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected LongTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new LongTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetInt64(ordinal);
}

[Experimental("EFMICRO001")]
public class FloatTypeMapping : TypeMapping
{
    public FloatTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Single, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(float), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected FloatTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new FloatTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetFloat(ordinal);

    /// <summary><c>CAST(0.1 AS real)</c>: a plain <c>0.1</c> is a decimal or a double, which no stored <c>real</c> equals.</summary>
    protected override string GenerateNonNullSqlLiteral(object value) => $"CAST({((float)value).ToString("R", CultureInfo.InvariantCulture)} AS real)";
}

[Experimental("EFMICRO001")]
public class DoubleTypeMapping : TypeMapping
{
    public DoubleTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Double, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(double), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected DoubleTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    /// <summary>Formats a double so it round-trips.</summary>
    protected virtual string FormatDouble(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new DoubleTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetDouble(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => FormatDouble((double)value);
}

[Experimental("EFMICRO001")]
public class DecimalTypeMapping : TypeMapping
{
    public DecimalTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Decimal, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(decimal), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected DecimalTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new DecimalTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetDecimal(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => ((decimal)value).ToString("0.0###########################", CultureInfo.InvariantCulture);
}

[Experimental("EFMICRO001")]
public class StringTypeMapping : TypeMapping
{
    public StringTypeMapping(string storeType, DbType? dbType = System.Data.DbType.String, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(string), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected StringTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    /// <summary>The prefix for Unicode string literals (<c>N</c> on SQL Server).</summary>
    protected virtual string UnicodePrefix => string.Empty;

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new StringTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetString(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => QuoteString((string)value, IsUnicode ? UnicodePrefix : "");
}

[Experimental("EFMICRO001")]
public class GuidTypeMapping : TypeMapping
{
    public GuidTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Guid, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(Guid), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected GuidTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new GuidTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetGuid(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => QuoteString(((Guid)value).ToString("D"));
}

[Experimental("EFMICRO001")]
public class ByteArrayTypeMapping : TypeMapping
{
    public ByteArrayTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Binary, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(byte[]), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected ByteArrayTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new ByteArrayTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetFieldValue<byte[]>(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => "0x" + Convert.ToHexString((byte[])value);
}

[Experimental("EFMICRO001")]
public class DateTimeTypeMapping : TypeMapping
{
    public DateTimeTypeMapping(string storeType, DbType? dbType = System.Data.DbType.DateTime2, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(DateTime), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected DateTimeTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    /// <summary>The format of DateTime literals.</summary>
    protected virtual string DateTimeFormat => "yyyy-MM-dd'T'HH:mm:ss.fffffff";

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new DateTimeTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetDateTime(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => QuoteString(((DateTime)value).ToString(DateTimeFormat, CultureInfo.InvariantCulture));
}

[Experimental("EFMICRO001")]
public class DateTimeOffsetTypeMapping : TypeMapping
{
    public DateTimeOffsetTypeMapping(string storeType, DbType? dbType = System.Data.DbType.DateTimeOffset, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(DateTimeOffset), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected DateTimeOffsetTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new DateTimeOffsetTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetFieldValue<DateTimeOffset>(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => QuoteString(((DateTimeOffset)value).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture));
}

[Experimental("EFMICRO001")]
public class DateOnlyTypeMapping : TypeMapping
{
    public DateOnlyTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Date, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(DateOnly), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected DateOnlyTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new DateOnlyTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetFieldValue<DateOnly>(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => QuoteString(((DateOnly)value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
}

[Experimental("EFMICRO001")]
public class TimeOnlyTypeMapping : TypeMapping
{
    public TimeOnlyTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Time, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(TimeOnly), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected TimeOnlyTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new TimeOnlyTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetFieldValue<TimeOnly>(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => QuoteString(((TimeOnly)value).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
}

[Experimental("EFMICRO001")]
public class TimeSpanTypeMapping : TypeMapping
{
    public TimeSpanTypeMapping(string storeType, DbType? dbType = System.Data.DbType.Time, int? size = null, int? precision = null, int? scale = null, bool unicode = false, bool fixedLength = false)
        : this(new TypeMappingParameters(typeof(TimeSpan), storeType, dbType, size, precision, scale, unicode, fixedLength))
    {
    }

    protected TimeSpanTypeMapping(TypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override TypeMapping Clone(TypeMappingParameters parameters) => new TimeSpanTypeMapping(parameters);

    public override object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetFieldValue<TimeSpan>(ordinal);

    protected override string GenerateNonNullSqlLiteral(object value) => QuoteString(((TimeSpan)value).ToString("c", CultureInfo.InvariantCulture));
}
