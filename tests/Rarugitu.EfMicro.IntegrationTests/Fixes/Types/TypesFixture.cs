using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

/// <summary>
/// One database per provider with the tables of the "types" fixes (store types, literals and parameters, PostgreSQL
/// DateTime rules): <see cref="TypesSchema"/>, and of the provider fixes: <see cref="ProviderSchema"/>. Shared by every test class of
/// both areas.
/// </summary>
public abstract class TypesFixture : IAsyncLifetime
{
    public abstract ProviderKind Provider { get; }

    public bool IsSqlServer => Provider == ProviderKind.SqlServer;

    public abstract ValueTask InitializeAsync();

    public abstract ValueTask DisposeAsync();

    /// <summary>Applies the provider (a data source on PostgreSQL, a connection string on SQL Server).</summary>
    public abstract MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        where TContext : MicroContext;

    /// <summary>A new raw ADO.NET connection (not opened) for arranging and checking data without the library.</summary>
    public abstract DbConnection CreateConnection();

    public MicroContextOptions<TContext> Options<TContext>(Action<MicroContextOptionsBuilder<TContext>>? configure = null)
        where TContext : MicroContext
    {
        EnsureAvailable();
        var builder = UseProvider(new MicroContextOptionsBuilder<TContext>());
        configure?.Invoke(builder);
        return builder.Options;
    }

    /// <summary>Quotes an identifier for raw SQL.</summary>
    public string Q(string identifier) => IsSqlServer ? $"[{identifier}]" : $"\"{identifier}\"";

    /// <summary>Runs raw SQL and returns the first column of the first row.</summary>
    public async Task<object?> ScalarAsync(string sql, CancellationToken cancellationToken, params DbParameter[] parameters)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is DBNull ? null : value;
    }

    public async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    protected virtual void EnsureAvailable()
    {
    }
}

/// <summary>PostgreSQL via Testcontainers (<c>postgres:15</c>, or <c>EFMICRO_PG_IMAGE</c>).</summary>
public sealed class TypesPostgreSqlFixture : TypesFixture
{
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("EFMICRO_PG_IMAGE") ?? "postgres:15").Build();

    private NpgsqlDataSource? _dataSource;

    public override ProviderKind Provider => ProviderKind.PostgreSql;

    public string ConnectionString => _container.GetConnectionString();

    public NpgsqlDataSource DataSource => _dataSource ?? throw new InvalidOperationException("The fixture is not initialized.");

    public override async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _dataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var connection = await _dataSource.OpenConnectionAsync();
        await SpecFixture.RunScriptAsync(connection, TypesSchema.PostgreSql);
        await SpecFixture.RunScriptAsync(connection, ProviderSchema.PostgreSql);

        // The script creates types (citext, an enum): load them, as an application connecting afterwards would.
        await connection.ReloadTypesAsync();
    }

    public override MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        => builder.UseNpgsql(DataSource);

    public override DbConnection CreateConnection() => DataSource.CreateConnection();

    public override async ValueTask DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}

/// <summary>SQL Server, only when <c>EFMICRO_SQLSERVER=1</c> or <c>EFMICRO_SQLSERVER_CONNECTION</c>; otherwise its tests are skipped.</summary>
public sealed class TypesSqlServerFixture : TypesFixture
{
    private SqlServerTestDatabase? _database;
    private string? _connectionString;

    public override ProviderKind Provider => ProviderKind.SqlServer;

    public override async ValueTask InitializeAsync()
    {
        if (!SqlServerFixture.IsEnabled)
        {
            return;
        }

        _database = await SqlServerTestDatabase.CreateAsync("EfMicroTypes");
        _connectionString = _database.ConnectionString;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await SpecFixture.RunScriptAsync(connection, TypesSchema.SqlServer);
        await SpecFixture.RunScriptAsync(connection, ProviderSchema.SqlServer);
    }

    public override MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        => builder.UseSqlServer(_connectionString!);

    public override DbConnection CreateConnection()
    {
        EnsureAvailable();
        return new SqlConnection(_connectionString);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    protected override void EnsureAvailable() => Assert.SkipUnless(SqlServerFixture.IsEnabled, SqlServerFixture.SkipReason);
}

[CollectionDefinition(Name)]
public sealed class TypesPostgreSqlCollection : ICollectionFixture<TypesPostgreSqlFixture>
{
    public const string Name = "Fixes.Types.PostgreSql";
}

[CollectionDefinition(Name)]
public sealed class TypesSqlServerCollection : ICollectionFixture<TypesSqlServerFixture>
{
    public const string Name = "Fixes.Types.SqlServer";
}
