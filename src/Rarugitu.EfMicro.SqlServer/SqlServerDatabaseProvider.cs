using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.SqlClient;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.SqlServer.Query;
using Rarugitu.EfMicro.SqlServer.Storage;
using Rarugitu.EfMicro.SqlServer.Update;
using Rarugitu.EfMicro.Storage;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.SqlServer;

/// <summary>The SQL Server provider (Microsoft.Data.SqlClient).</summary>
[Experimental("EFMICRO001")]
public sealed class SqlServerDatabaseProvider : DatabaseProvider
{
    private readonly SqlServerOptionsBuilder _options;
    private SqlExpressionFactory? _sqlExpressionFactory;

    internal SqlServerDatabaseProvider(SqlServerOptionsBuilder options) => _options = options;

    /// <summary>A provider without connection details, for model building and SQL generation (tests, tooling).</summary>
    public SqlServerDatabaseProvider()
        : this(new SqlServerOptionsBuilder())
    {
    }

    public override string Name => "SqlServer";

    public override int MaxParameterCount => 2100;

    public override bool SupportsBooleanPredicatesInProjection => false;

    public override bool SupportsSubqueriesInAggregates => false;

    public override DbConnection? Connection => _options.Connection;

    public override int? CommandTimeout => _options.Timeout;

    public override int MaxBatchSize => _options.BatchSize;

    public override TypeMappingSource TypeMappings => SqlServerTypeMappingSource.Instance;

    public override UpdateSqlGenerator UpdateSqlGenerator { get; } = new SqlServerUpdateSqlGenerator();

    public override string? DefaultSchema => null;

    public override DbConnection CreateConnection()
        => _options.ConnectionString is null
            ? throw new InvalidOperationException("EF Micro: no SQL Server connection string or connection was configured. Call UseSqlServer(connectionString).")
            : _options.CreateConnection();

    public override QuerySqlGenerator CreateQuerySqlGenerator() => new SqlServerQuerySqlGenerator();

    public override SqlExpressionFactory SqlExpressionFactory => _sqlExpressionFactory ??= new SqlServerSqlExpressionFactory(TypeMappings);

    public override IReadOnlyList<IMethodCallTranslator> MethodTranslators { get; } = [SqlServerTranslators.Instance];

    public override IReadOnlyList<IMemberTranslator> MemberTranslators { get; } = [SqlServerTranslators.Instance];

    public override SqlExpression PostProcess(SqlExpression expression)
        => expression is SelectExpression ? new SearchConditionConverter(SqlExpressionFactory).Visit(expression)! : expression;

    public override string DelimitIdentifier(string identifier) => SqlServerQuerySqlGenerator.Bracket(identifier);

    public override bool EnlistsInAmbientTransaction(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return new SqlConnectionStringBuilder(connection.ConnectionString).Enlist;
    }

    /// <summary>
    /// The SQL Server error number (<see cref="SqlException.Number"/>, e.g. <c>2627</c>), as the OpenTelemetry database
    /// semantic conventions ask for SQL Server's <c>error.type</c> and <c>db.response.status_code</c> (A-5).
    /// </summary>
    public override string? GetErrorCode(DbException exception)
        => exception is SqlException sqlException
            ? sqlException.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : base.GetErrorCode(exception);

    /// <summary>
    /// Error 515 ("Cannot insert the value NULL into column 'X', table '…'"); the column is read from the message, so it is
    /// empty when the server's language words it differently.
    /// </summary>
    public override string? GetNotNullViolationColumn(DbException exception)
    {
        if (exception is not SqlException { Number: 515 } sqlException)
        {
            return null;
        }

        var message = sqlException.Message;
        var start = message.IndexOf("column '", StringComparison.Ordinal);
        if (start < 0)
        {
            return string.Empty;
        }

        start += "column '".Length;
        var end = message.IndexOf('\'', start);
        return end > start ? message[start..end] : string.Empty;
    }

    public override void ValidateModel(IModel model, ICollection<string> errors)
    {
        foreach (var entityType in model.EntityTypes)
        {
            foreach (var property in entityType.ColumnProperties)
            {
                if (property.IsRowVersion && property.ClrType != typeof(byte[]))
                {
                    errors.Add(
                        $"'{entityType.DisplayName}.{property.Name}' is a row version of type '{property.ClrType.Name}', but SQL Server row versions (rowversion) must be 'byte[]' (CON-1).");
                }

                var stored = StoredType(property);
                if (property.Precision > 38 && stored == typeof(decimal))
                {
                    errors.Add($"The precision of '{entityType.DisplayName}.{property.Name}' is {property.Precision}; SQL Server decimal columns allow at most 38.");
                }

                if (property.Precision > 7
                    && (stored == typeof(DateTime) || stored == typeof(DateTimeOffset) || stored == typeof(TimeOnly) || stored == typeof(TimeSpan)))
                {
                    errors.Add(
                        $"The precision of '{entityType.DisplayName}.{property.Name}' is {property.Precision}; SQL Server datetime2, datetimeoffset and time columns "
                        + "allow a fractional-seconds precision of at most 7.");
                }

                if (property.ColumnType is { } columnType && InvalidLength(columnType) is { } problem)
                {
                    errors.Add($"The store type '{columnType}' of '{entityType.DisplayName}.{property.Name}' is not a valid SQL Server type: {problem}");
                }
            }
        }
    }

    /// <summary>The type of the values sent to the database: the converter's provider type, or the property's type.</summary>
    private static Type StoredType(IProperty property)
    {
        var type = property.ValueConverter?.ProviderClrType ?? property.ClrType;
        return Nullable.GetUnderlyingType(type) ?? type;
    }

    /// <summary>
    /// Why the length of a configured character or binary store type is out of range (M-12): <c>nvarchar(n)</c> and
    /// <c>nchar(n)</c> take 1 to 4000, <c>varchar(n)</c>, <c>char(n)</c>, <c>varbinary(n)</c> and <c>binary(n)</c> 1 to 8000;
    /// longer values need <c>(max)</c>, which the fixed-length types don't have. A length configured with
    /// <c>HasMaxLength</c> above the limit is not an error: it maps to <c>nvarchar(max)</c>/<c>varbinary(max)</c>, as in EF Core.
    /// </summary>
    private static string? InvalidLength(string columnType)
    {
        var name = StoreTypeName.Parse(columnType);
        var (limit, fixedLength, unit) = name.BaseName switch
        {
            "nvarchar" or "national character varying" or "national char varying" => (4000, false, "characters"),
            "nchar" or "national character" or "national char" => (4000, true, "characters"),
            "varchar" or "character varying" or "char varying" => (8000, false, "characters"),
            "char" or "character" => (8000, true, "characters"),
            "varbinary" or "binary varying" => (8000, false, "bytes"),
            "binary" => (8000, true, "bytes"),
            _ => (0, false, ""),
        };
        if (limit == 0)
        {
            return null;
        }

        if (name.IsMax)
        {
            return fixedLength ? $"the fixed-length type '{name.BaseName}' has no (max); use the varying type for longer values." : null;
        }

        return name.Size is { } size && (size < 1 || size > limit)
            ? $"'{name.BaseName}' takes a length from 1 to {limit} {unit}" + (fixedLength ? "." : "; use (max) for longer values.")
            : null;
    }
}
