using System.Data.Common;
using System.Globalization;
#if SAMPLE_SQLSERVER
using Microsoft.Data.SqlClient;
#else
using Npgsql;
#endif
using Rarugitu.EfMicro.AotSample.Model;

namespace Rarugitu.EfMicro.AotSample;

internal enum SampleProvider
{
    PostgreSql,
    SqlServer,
}

/// <summary>
/// Everything that differs between the providers: configuration, the connection string variable, raw ADO.NET, row
/// versions and the expected SQL. The provider is chosen at build time (the SampleProvider property): one binary
/// references one provider, like an application.
/// </summary>
internal static class SampleDatabase
{
#if SAMPLE_SQLSERVER
    public static SampleProvider Provider => SampleProvider.SqlServer;
#else
    public static SampleProvider Provider => SampleProvider.PostgreSql;
#endif

    public static bool IsSqlServer => Provider == SampleProvider.SqlServer;

    /// <summary>The environment variable holding the connection string of the sample database.</summary>
    public static string ConnectionVariable => IsSqlServer ? "EFMICRO_SQLSERVER_CONNECTION" : "EFMICRO_PG_CONNECTION";

    /// <summary>A connection string for the sections that only build models and SQL: it is never opened.</summary>
    public static string OfflineConnectionString => IsSqlServer ? "Server=localhost;Database=efmicro_sample" : "Host=localhost;Database=efmicro_sample";

    /// <summary>
    /// Whether a client-generated Guid key has the provider's form (MAP-10): version 7 on PostgreSQL; on SQL Server a
    /// SQL Server-ordered Guid (random version 4 bytes with an increasing counter in the bytes SQL Server compares first).
    /// </summary>
    public static bool IsGeneratedGuidKey(Guid key) => key != Guid.Empty && key.Version == (IsSqlServer ? 4 : 7);

    /// <summary>
    /// Whether SQL Server Guid keys generated one after another sort in that order under SQL Server's comparison
    /// (<see cref="System.Data.SqlTypes.SqlGuid"/>). Version 7 Guids are ordered only by millisecond, so PostgreSQL's
    /// keys of one batch are not checked.
    /// </summary>
    public static bool InSqlServerOrder(IReadOnlyList<Guid> keys)
    {
        for (var i = 1; i < keys.Count; i++)
        {
            if (new System.Data.SqlTypes.SqlGuid(keys[i - 1]).CompareTo(new System.Data.SqlTypes.SqlGuid(keys[i])) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The OpenTelemetry <c>db.system.name</c> EF Micro reports for the provider.</summary>
    public static string DbSystemName => IsSqlServer ? "microsoft.sql_server" : "postgresql";

    public static TBuilder Use<TBuilder>(TBuilder builder, string connectionString)
        where TBuilder : MicroContextOptionsBuilder
    {
#if SAMPLE_SQLSERVER
        builder.UseSqlServer(connectionString);
#else
        builder.UseNpgsql(connectionString);
#endif
        return builder;
    }

    public static TBuilder Use<TBuilder>(TBuilder builder, DbConnection connection)
        where TBuilder : MicroContextOptionsBuilder
    {
#if SAMPLE_SQLSERVER
        builder.UseSqlServer(connection);
#else
        builder.UseNpgsql(connection);
#endif
        return builder;
    }

#if SAMPLE_SQLSERVER
    public static DbConnection CreateConnection(string connectionString) => new SqlConnection(connectionString);

    /// <summary>Whether <paramref name="exception"/> is the provider's own error for a failed statement.</summary>
    public static bool IsProviderError(Exception? exception) => exception is SqlException;
#else
    public static DbConnection CreateConnection(string connectionString) => new NpgsqlConnection(connectionString);

    /// <summary>Whether <paramref name="exception"/> is the provider's own error for a failed statement.</summary>
    public static bool IsProviderError(Exception? exception) => exception is PostgresException;
#endif

    /// <summary>Runs <paramref name="sql"/> (one statement with an <c>@id</c> parameter) and returns the scalar result.</summary>
    public static async Task<object?> ScalarAsync(string connectionString, string sql, int id)
    {
        await using var connection = CreateConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@id";
        parameter.Value = id;
        command.Parameters.Add(parameter);
        return await command.ExecuteScalarAsync();
    }

    /// <summary>
    /// The customer's row version as text, or null when it was never read: PostgreSQL's <c>xmin</c> (<see cref="Customer.Version"/>)
    /// or a SQL Server <c>rowversion</c> column (<see cref="Customer.RowVersion"/>) (CON-1).
    /// </summary>
    public static string? RowVersion(Customer customer)
        => IsSqlServer
            ? customer.RowVersion is { Length: > 0 } bytes ? Convert.ToHexString(bytes) : null
            : customer.Version != 0 ? customer.Version.ToString(CultureInfo.InvariantCulture) : null;
}
