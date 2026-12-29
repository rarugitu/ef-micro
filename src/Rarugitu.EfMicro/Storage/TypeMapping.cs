using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Storage;

/// <summary>The facets of a <see cref="TypeMapping"/>.</summary>
[Experimental("EFMICRO001")]
public readonly record struct TypeMappingParameters(
    Type ProviderClrType,
    string StoreType,
    DbType? DbType = null,
    int? Size = null,
    int? Precision = null,
    int? Scale = null,
    bool IsUnicode = false,
    bool IsFixedLength = false,
    ValueConverter? Converter = null);

/// <summary>
/// Maps a CLR type to a store type: creates parameters, renders literals and reads values (MAP-9, PRV-3).
/// A mapping may carry a <see cref="ValueConverter"/>; then <see cref="ClrType"/> is the model type.
/// </summary>
[Experimental("EFMICRO001")]
public abstract class TypeMapping
{
    protected TypeMapping(TypeMappingParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters.ProviderClrType);
        ArgumentException.ThrowIfNullOrEmpty(parameters.StoreType);
        Parameters = parameters;
        HasTypedRead = this is BoolTypeMapping or ByteTypeMapping or ShortTypeMapping or IntTypeMapping or LongTypeMapping or FloatTypeMapping
            or DoubleTypeMapping or DecimalTypeMapping or StringTypeMapping or GuidTypeMapping or ByteArrayTypeMapping or DateTimeTypeMapping
            or DateTimeOffsetTypeMapping or DateOnlyTypeMapping or TimeOnlyTypeMapping or TimeSpanTypeMapping;
    }

    /// <summary>
    /// Whether <see cref="ReadProviderValue"/> is the standard typed getter for <see cref="ProviderClrType"/>
    /// (<c>GetInt32</c>, <c>GetString</c>, <c>GetFieldValue&lt;T&gt;</c>, ...), so typed shapers may call that getter directly
    /// instead of boxing (see <c>Query.Execution.TypedReader</c>). True for the standard mappings and their subclasses,
    /// which must therefore keep reading <see cref="ProviderClrType"/> with that getter.
    /// </summary>
    internal bool HasTypedRead { get; }

    public TypeMappingParameters Parameters { get; }

    /// <summary>The CLR type of values in the model (the converter's model type, or the provider type).</summary>
    public Type ClrType => Parameters.Converter?.ModelClrType ?? Parameters.ProviderClrType;

    /// <summary>The CLR type of values sent to and read from ADO.NET.</summary>
    public Type ProviderClrType => Parameters.ProviderClrType;

    public string StoreType => Parameters.StoreType;

    public DbType? DbType => Parameters.DbType;

    public int? Size => Parameters.Size;

    public int? Precision => Parameters.Precision;

    public int? Scale => Parameters.Scale;

    public bool IsUnicode => Parameters.IsUnicode;

    public bool IsFixedLength => Parameters.IsFixedLength;

    public ValueConverter? Converter => Parameters.Converter;

    /// <summary>Creates a copy of this mapping with different facets. Subclasses return their own type.</summary>
    protected abstract TypeMapping Clone(TypeMappingParameters parameters);

    /// <summary>Returns a mapping that first applies <paramref name="converter"/> (model → this mapping's model type).</summary>
    public TypeMapping WithConverter(ValueConverter? converter)
    {
        if (converter is null)
        {
            return this;
        }

        var composed = Converter is null ? converter : converter.ComposeWith(Converter);
        return Clone(Parameters with { Converter = composed });
    }

    /// <summary>Returns a mapping with a different store type and facets.</summary>
    public TypeMapping WithFacets(string? storeType = null, int? size = null, int? precision = null, int? scale = null, bool? unicode = null, bool? fixedLength = null)
        => Clone(Parameters with
        {
            StoreType = storeType ?? Parameters.StoreType,
            Size = size ?? Parameters.Size,
            Precision = precision ?? Parameters.Precision,
            Scale = scale ?? Parameters.Scale,
            IsUnicode = unicode ?? Parameters.IsUnicode,
            IsFixedLength = fixedLength ?? Parameters.IsFixedLength,
        });

    /// <summary>Reads a non-null provider value of <see cref="ProviderClrType"/>.</summary>
    public virtual object ReadProviderValue(DbDataReader reader, int ordinal) => reader.GetValue(ordinal);

    /// <summary>Reads a value and converts it to the model type; returns <see langword="null"/> for NULL.</summary>
    public object? ReadValue(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var value = ReadProviderValue(reader, ordinal);
        return Converter is null ? value : Converter.ConvertFromProvider(value);
    }

    /// <summary>
    /// Converts a model value to the value sent to the database: applies the converter, then the store type's rules
    /// (<see cref="NormalizeProviderValue"/>). Every sending path uses it: parameters, collection elements, literals and
    /// <c>ToQueryString</c> declarations, so a value the store type cannot hold fails the same way everywhere.
    /// </summary>
    public object? ToProviderValue(object? value)
    {
        var providerValue = value is null || Converter is null ? value : Converter.ConvertToProvider(value);
        if (providerValue is Enum)
        {
            // An enum sent as a number (an enum compared with an int column): as a literal it would write its name into the SQL.
            providerValue = System.Convert.ChangeType(providerValue, Enum.GetUnderlyingType(providerValue.GetType()), CultureInfo.InvariantCulture);
        }

        return providerValue is null ? null : NormalizeProviderValue(providerValue);
    }

    /// <summary>
    /// Applies the store type's rules to a non-null provider value before it is sent (for example, PostgreSQL's
    /// <c>timestamp with time zone</c> takes UTC date-times only). Throws <see cref="InvalidOperationException"/> when the
    /// store type cannot hold the value. The default returns the value unchanged.
    /// </summary>
    protected virtual object NormalizeProviderValue(object providerValue) => providerValue;

    /// <summary>Converts a provider value to the model value (applies the converter).</summary>
    public object? FromProviderValue(object? value)
        => value is null || Converter is null ? value : Converter.ConvertFromProvider(value);

    /// <summary>Creates a parameter holding <paramref name="value"/> (a model value) and adds nothing to the command.</summary>
    public virtual DbParameter CreateParameter(DbCommand command, string name, object? value, bool nullable = true)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = ToProviderValue(value) ?? DBNull.Value;
        if (DbType is { } dbType)
        {
            parameter.DbType = dbType;
        }

        if (nullable || value is null)
        {
            parameter.IsNullable = true;
        }

        ConfigureParameter(parameter);
        return parameter;
    }

    /// <summary>Sets provider-specific parameter facets (size, precision, provider type).</summary>
    protected virtual void ConfigureParameter(DbParameter parameter)
    {
    }

    /// <summary>Renders a model value as a SQL literal.</summary>
    public string GenerateSqlLiteral(object? value)
    {
        var providerValue = ToProviderValue(value);
        return providerValue is null ? "NULL" : GenerateNonNullSqlLiteral(providerValue);
    }

    /// <summary>Renders a non-null provider value as a SQL literal.</summary>
    protected virtual string GenerateNonNullSqlLiteral(object value)
        => value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value.ToString()!;

    /// <summary>Escapes and quotes a string literal.</summary>
    protected static string QuoteString(string value, string prefix = "")
        => prefix + "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    public override string ToString() => $"{StoreType} ({ClrType.Name})";
}
