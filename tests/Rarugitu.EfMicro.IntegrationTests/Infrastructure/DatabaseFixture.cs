using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Infrastructure;

/// <summary>A database with the test schema, shared by one test collection (ARCHITECTURE.md §9).</summary>
public interface IDatabaseFixture
{
    ProviderKind Provider { get; }

    /// <summary>Creates a context for <paramref name="tenantId"/>; skips the test when the database is unavailable.</summary>
    ShopContext CreateContext(Guid? tenantId = null, Action<MicroContextOptionsBuilder>? configure = null);

    /// <summary>Opens a raw ADO.NET connection (for arranging data and interop tests).</summary>
    DbConnection CreateConnection();
}

/// <summary>Runs the provider's schema script; statements are separated by lines containing only <c>GO</c>.</summary>
internal static class SchemaScript
{
    public static async Task RunAsync(DbConnection connection, string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Infrastructure", "Schema", fileName);
        var script = await File.ReadAllTextAsync(path);
        foreach (var batch in script.Split(["\nGO\n", "\nGO\r\n", "\r\nGO\r\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.IsNullOrWhiteSpace(batch))
            {
                continue;
            }

            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            await command.ExecuteNonQueryAsync();
        }
    }
}

/// <summary>PostgreSQL in Docker via Testcontainers. Image: <c>postgres:15</c>, or <c>EFMICRO_PG_IMAGE</c>.</summary>
public sealed class PostgreSqlFixture : IDatabaseFixture, IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Environment.GetEnvironmentVariable("EFMICRO_PG_IMAGE") ?? "postgres:15").Build();
    private NpgsqlDataSource? _dataSource;

    public ProviderKind Provider => ProviderKind.PostgreSql;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _dataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var connection = await _dataSource.OpenConnectionAsync();
        await SchemaScript.RunAsync(connection, "PostgreSql.sql");
    }

    public ShopContext CreateContext(Guid? tenantId = null, Action<MicroContextOptionsBuilder>? configure = null)
    {
        var builder = new MicroContextOptionsBuilder<ShopContext>().UseNpgsql(_dataSource!);
        configure?.Invoke(builder);
        return new(builder.Options, ProviderKind.PostgreSql, tenantId ?? TestData.DefaultTenant);
    }

    public DbConnection CreateConnection() => _dataSource!.CreateConnection();

    public async ValueTask DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}

/// <summary>
/// SQL Server in Docker via Testcontainers, only when <c>EFMICRO_SQLSERVER=1</c> (the image is x64-only, so it is
/// skipped on arm64 development machines). Otherwise every test using it is skipped with a clear reason.
/// </summary>
public sealed class SqlServerFixture : IDatabaseFixture, IAsyncLifetime
{
    public const string SkipReason = "SQL Server integration tests run only when EFMICRO_SQLSERVER=1 (the SQL Server image needs an x64 Docker host).";

    private MsSqlContainer? _container;

    public static bool IsEnabled => Environment.GetEnvironmentVariable("EFMICRO_SQLSERVER") == "1";

    public ProviderKind Provider => ProviderKind.SqlServer;

    public async ValueTask InitializeAsync()
    {
        if (!IsEnabled)
        {
            return;
        }

        _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await _container.StartAsync();
        await using var connection = new SqlConnection(_container.GetConnectionString());
        await connection.OpenAsync();
        await SchemaScript.RunAsync(connection, "SqlServer.sql");
    }

    public ShopContext CreateContext(Guid? tenantId = null, Action<MicroContextOptionsBuilder>? configure = null)
    {
        Assert.SkipUnless(IsEnabled, SkipReason);
        var builder = new MicroContextOptionsBuilder<ShopContext>().UseSqlServer(_container!.GetConnectionString());
        configure?.Invoke(builder);
        return new(builder.Options, ProviderKind.SqlServer, tenantId ?? TestData.DefaultTenant);
    }

    public DbConnection CreateConnection()
    {
        Assert.SkipUnless(IsEnabled, SkipReason);
        return new SqlConnection(_container!.GetConnectionString());
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class PostgreSqlCollection : ICollectionFixture<PostgreSqlFixture>
{
    public const string Name = "PostgreSql";
}

[CollectionDefinition(Name)]
public sealed class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "SqlServer";
}
