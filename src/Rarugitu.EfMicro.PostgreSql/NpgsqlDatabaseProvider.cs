using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Npgsql;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.PostgreSql.Query;
using Rarugitu.EfMicro.PostgreSql.Storage;
using Rarugitu.EfMicro.PostgreSql.Update;
using Rarugitu.EfMicro.Providers;
using Rarugitu.EfMicro.Query.Sql;
using Rarugitu.EfMicro.Storage;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.PostgreSql;

/// <summary>The PostgreSQL provider (Npgsql).</summary>
[Experimental("EFMICRO001")]
public sealed class NpgsqlDatabaseProvider : DatabaseProvider
{
    private readonly NpgsqlOptionsBuilder _options;

    internal NpgsqlDatabaseProvider(NpgsqlOptionsBuilder options) => _options = options;

    /// <summary>A provider without connection details, for model building and SQL generation (tests, tooling).</summary>
    public NpgsqlDatabaseProvider()
        : this(new NpgsqlOptionsBuilder())
    {
    }

    public override string Name => "PostgreSql";

    public override int MaxParameterCount => 65535;

    public override bool SupportsBooleanPredicatesInProjection => true;

    public override DbDataSource? DataSource => _options.DataSource;

    public override DbConnection? Connection => _options.Connection;

    public override int? CommandTimeout => _options.Timeout;

    public override int MaxBatchSize => _options.BatchSize;

    public override TypeMappingSource TypeMappings => NpgsqlTypeMappingSource.Instance;

    public override UpdateSqlGenerator UpdateSqlGenerator { get; } = new NpgsqlUpdateSqlGenerator();

    public override string? DefaultSchema => null;

    /// <summary>PostgreSQL's row version is the <c>xmin</c> system column (CON-1).</summary>
    public override string? RowVersionColumnName => "xmin";

    public override DbConnection CreateConnection()
        => _options.ConnectionString is null
            ? throw new InvalidOperationException("EF Micro: no PostgreSQL connection string, data source or connection was configured. Call UseNpgsql(...).")
            : new NpgsqlConnection(_options.ConnectionString);

    public override QuerySqlGenerator CreateQuerySqlGenerator() => new NpgsqlQuerySqlGenerator();

    public override IReadOnlyList<IMethodCallTranslator> MethodTranslators { get; } = [NpgsqlTranslators.Instance];

    public override IReadOnlyList<IMemberTranslator> MemberTranslators { get; } = [NpgsqlTranslators.Instance];

    /// <summary>Quoted identifiers are case-sensitive in PostgreSQL: <c>"id"</c> and <c>"ID"</c> are two columns.</summary>
    public override StringComparer IdentifierComparer => StringComparer.Ordinal;

    public override string DelimitIdentifier(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public override void ValidateModel(IModel model, ICollection<string> errors)
    {
        foreach (var entityType in model.EntityTypes)
        {
            foreach (var property in entityType.ColumnProperties)
            {
                if (property.IsRowVersion && property.ClrType != typeof(uint))
                {
                    errors.Add(
                        $"'{entityType.DisplayName}.{property.Name}' is a row version of type '{property.ClrType.Name}', but PostgreSQL row versions use the xmin system column and must be 'uint' (CON-1).");
                }

                if (property.Precision > 1000 && property.TypeMapping.ProviderClrType == typeof(decimal))
                {
                    errors.Add($"The precision of '{entityType.DisplayName}.{property.Name}' is {property.Precision}; PostgreSQL numeric columns allow at most 1000.");
                }
            }
        }
    }
}
