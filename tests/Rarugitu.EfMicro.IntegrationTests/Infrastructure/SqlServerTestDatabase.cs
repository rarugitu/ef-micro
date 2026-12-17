using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace Rarugitu.EfMicro.IntegrationTests.Infrastructure;

/// <summary>
/// An empty SQL Server database for one fixture. When <c>EFMICRO_SQLSERVER_CONNECTION</c> names a server (for example
/// SQL Server in Docker on the developer's machine, reached from an arm64 sandbox), the database is created there under
/// a unique name and dropped on dispose. Otherwise a Testcontainers container is started for it (CI).
/// </summary>
public sealed class SqlServerTestDatabase : IAsyncDisposable
{
    public const string ConnectionVariable = "EFMICRO_SQLSERVER_CONNECTION";

    private const string Image = "mcr.microsoft.com/mssql/server:2022-latest";

    private readonly MsSqlContainer? _container;
    private readonly string _serverConnectionString;
    private readonly string _name;

    private SqlServerTestDatabase(MsSqlContainer? container, string serverConnectionString, string name)
    {
        _container = container;
        _serverConnectionString = serverConnectionString;
        _name = name;
        ConnectionString = new SqlConnectionStringBuilder(serverConnectionString) { InitialCatalog = name }.ConnectionString;
    }

    /// <summary>The existing server's connection string, or null when the tests start their own container.</summary>
    public static string? ExternalServer =>
        Environment.GetEnvironmentVariable(ConnectionVariable) is { Length: > 0 } value ? value : null;

    /// <summary>The connection string of the fixture's database.</summary>
    public string ConnectionString { get; }

    /// <summary>Creates the database: <paramref name="name"/> in a new container, or a unique name on an existing server.</summary>
    public static async Task<SqlServerTestDatabase> CreateAsync(string name)
    {
        MsSqlContainer? container = null;
        var server = ExternalServer;
        if (server is null)
        {
            container = new MsSqlBuilder(Image).Build();
            await container.StartAsync();
            server = container.GetConnectionString();
        }
        else
        {
            name = $"{name}_{Guid.NewGuid():N}";
        }

        var database = new SqlServerTestDatabase(container, server, name);
        await database.RunOnMasterAsync($"CREATE DATABASE [{name}]");
        return database;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            return;
        }

        SqlConnection.ClearAllPools();
        await RunOnMasterAsync($"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}]");
    }

    private async Task RunOnMasterAsync(string sql)
    {
        var master = new SqlConnectionStringBuilder(_serverConnectionString) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
