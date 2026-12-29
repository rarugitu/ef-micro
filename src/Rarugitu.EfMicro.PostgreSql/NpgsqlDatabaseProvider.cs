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
    private SqlExpressionFactory? _sqlExpressionFactory;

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

    public override SqlExpressionFactory SqlExpressionFactory => _sqlExpressionFactory ??= new NpgsqlSqlExpressionFactory(TypeMappings);

    public override IReadOnlyList<IMethodCallTranslator> MethodTranslators { get; } = [NpgsqlTranslators.Instance];

    public override IReadOnlyList<IMemberTranslator> MemberTranslators { get; } = [NpgsqlTranslators.Instance];

    /// <summary>Quoted identifiers are case-sensitive in PostgreSQL: <c>"id"</c> and <c>"ID"</c> are two columns.</summary>
    public override StringComparer IdentifierComparer => StringComparer.Ordinal;

    public override string DelimitIdentifier(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public override bool EnlistsInAmbientTransaction(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return new NpgsqlConnectionStringBuilder(connection.ConnectionString).Enlist;
    }

    /// <summary>Npgsql splits a command into statements, so the savepoint of a single-row write rides along with it.</summary>
    public override bool SupportsSavepointStatements => true;

    /// <summary>
    /// After any failed statement PostgreSQL aborts the transaction and answers a later <c>COMMIT</c> with
    /// <c>ROLLBACK</c>, without an error; Npgsql reports that as a successful commit. A statement in an aborted
    /// transaction fails with 25P02, so when the transaction may be aborted one is run first: the commit then either
    /// really commits or throws. A transaction in which only EF Micro's own commands ran, all successfully, commits in
    /// one round trip.
    /// </summary>
    public override async Task CommitTransactionAsync(DbTransaction transaction, bool mayBeAborted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (mayBeAborted)
        {
            await ThrowIfAbortedAsync(transaction, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A statement in an aborted transaction fails with 25P02 (in_failed_sql_transaction).</summary>
    public override bool IsTransactionAborted(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var probe = connection.CreateCommand();
        probe.CommandText = "SELECT 1";
        try
        {
            probe.ExecuteNonQuery();
            return false;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InFailedSqlTransaction)
        {
            return true;
        }
    }

    /// <inheritdoc cref="IsTransactionAborted"/>
    public override async ValueTask<bool> IsTransactionAbortedAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await using var probe = connection.CreateCommand();
        probe.CommandText = "SELECT 1";
        try
        {
            await probe.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InFailedSqlTransaction)
        {
            return true;
        }
    }

    private static async Task ThrowIfAbortedAsync(DbTransaction transaction, CancellationToken cancellationToken)
    {
        var connection = transaction.Connection
                         ?? throw new InvalidOperationException("EF Micro: the transaction has already completed (its Connection is null).");
        await using var probe = connection.CreateCommand();
        probe.Transaction = transaction;
        probe.CommandText = "SELECT 1";
        try
        {
            await probe.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InFailedSqlTransaction)
        {
            throw new InvalidOperationException(
                "EF Micro: the transaction cannot be committed because a command in it failed, and PostgreSQL then aborts the whole transaction (SQLSTATE 25P02). "
                + "It has been rolled back and nothing in it was saved. EF Micro's own writes undo a failure through a savepoint; "
                + "for other commands, roll back to a savepoint after the failure (MicroTransaction.RollbackToSavepointAsync) to keep the transaction usable.",
                e);
        }
    }

    /// <summary>SQLSTATE 23502 (not_null_violation) carries the column name.</summary>
    public override string? GetNotNullViolationColumn(DbException exception)
        => exception is PostgresException { SqlState: PostgresErrorCodes.NotNullViolation } postgres ? postgres.ColumnName ?? string.Empty : null;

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

                var stored = StoredType(property);
                if (property.Precision > 1000 && stored == typeof(decimal))
                {
                    errors.Add($"The precision of '{entityType.DisplayName}.{property.Name}' is {property.Precision}; PostgreSQL numeric columns allow at most 1000.");
                }

                if (property.Precision > 6
                    && (stored == typeof(DateTime) || stored == typeof(DateTimeOffset) || stored == typeof(TimeOnly) || stored == typeof(TimeSpan)))
                {
                    errors.Add(
                        $"The precision of '{entityType.DisplayName}.{property.Name}' is {property.Precision}; PostgreSQL timestamp, time and interval columns "
                        + "allow a fractional-seconds precision of at most 6.");
                }

                // M-12: character varying(n) and character(n) take a length from 1 to 10485760 (text has no limit). A
                // maximum length below 1 is reported by the core checks.
                if (property.TypeMapping.ProviderClrType == typeof(string) && property.TypeMapping.Size is { } length
                    && (length > MaxCharacterLength || (length < 1 && property.ColumnType is not null)))
                {
                    errors.Add(property.ColumnType is { } columnType
                        ? $"The store type '{columnType}' of '{entityType.DisplayName}.{property.Name}' is not a valid PostgreSQL type: character types take a length from 1 to {MaxCharacterLength}. Use text for longer values."
                        : $"The maximum length of '{entityType.DisplayName}.{property.Name}' is {length}; PostgreSQL character varying columns allow at most {MaxCharacterLength}. "
                          + "Leave the length unset to map the property to text.");
                }
            }
        }
    }

    /// <summary>The longest length PostgreSQL accepts for <c>character varying(n)</c> and <c>character(n)</c>.</summary>
    private const int MaxCharacterLength = 10485760;

    /// <summary>The type of the values sent to the database: the converter's provider type, or the property's type.</summary>
    private static Type StoredType(IProperty property)
    {
        var type = property.ValueConverter?.ProviderClrType ?? property.ClrType;
        return Nullable.GetUnderlyingType(type) ?? type;
    }
}
