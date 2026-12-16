using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;

/// <summary>
/// A database with the spec schema (<see cref="SpecSchema"/>), shared by every spec test of one provider. Tests never
/// change the seeded rows of the read-only domains (shop, filters, values, mapping); write tests use their own rows.
/// </summary>
public abstract class SpecFixture : IAsyncLifetime
{
    public abstract ProviderKind Provider { get; }

    public bool IsSqlServer => Provider == ProviderKind.SqlServer;

    /// <summary>The connection string of the test database (used for the connection-string and DbConnection variants).</summary>
    public abstract string ConnectionString { get; }

    public abstract ValueTask InitializeAsync();

    public abstract ValueTask DisposeAsync();

    /// <summary>Applies the provider through its default entry point (a data source on PostgreSQL, a connection string on SQL Server).</summary>
    public abstract MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        where TContext : MicroContext;

    /// <summary>Applies the provider with a plain connection string (CTX-5).</summary>
    public abstract MicroContextOptionsBuilder UseConnectionString(MicroContextOptionsBuilder builder, string connectionString);

    /// <summary>Applies the provider with an existing connection (CTX-5, TX-4).</summary>
    public abstract MicroContextOptionsBuilder UseConnection(MicroContextOptionsBuilder builder, DbConnection connection);

    /// <summary>Opens nothing: returns a new raw ADO.NET connection for arranging data and interop tests.</summary>
    public abstract DbConnection CreateConnection();

    public MicroContextOptions<TContext> Options<TContext>(Action<MicroContextOptionsBuilder<TContext>>? configure = null)
        where TContext : MicroContext
    {
        EnsureAvailable();
        var builder = UseProvider(new MicroContextOptionsBuilder<TContext>());
        configure?.Invoke(builder);
        return builder.Options;
    }

    public ShopDb Shop(Action<MicroContextOptionsBuilder<ShopDb>>? configure = null) => new(Options(configure));

    public WriteDb Write(Action<MicroContextOptionsBuilder<WriteDb>>? configure = null) => new(Options(configure));

    public FilterDb Filter(Guid tenantId, Action<MicroContextOptionsBuilder<FilterDb>>? configure = null)
        => new(Options(configure)) { TenantId = tenantId };

    public ValueDb Values(Action<MicroContextOptionsBuilder<ValueDb>>? configure = null) => new(Options(configure));

    public MappingDb Mapping(Action<MicroContextOptionsBuilder<MappingDb>>? configure = null) => new(Options(configure));

    public SnakeDb Snake() => new(Options<SnakeDb>(o => o.UseSnakeCaseNamingConvention()));

    public LowerDb Lower() => new(Options<LowerDb>(o => o.UseLowerCaseNamingConvention()));

    /// <summary>Quotes an identifier for raw SQL.</summary>
    public string Q(string identifier) => IsSqlServer ? $"[{identifier}]" : $"\"{identifier}\"";

    /// <summary>Runs raw SQL and returns the first column of the first row (tests may use raw SQL; the library doesn't).</summary>
    public async Task<object?> ScalarAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is DBNull ? null : value;
    }

    public async Task<long> CountAsync(string sql, CancellationToken cancellationToken)
        => Convert.ToInt64(await ScalarAsync(sql, cancellationToken));

    public async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>SQL literal for a boolean.</summary>
    public string Bool(bool value) => IsSqlServer ? (value ? "1" : "0") : (value ? "TRUE" : "FALSE");

    /// <summary>Inserts a row with raw SQL and returns its identity "Id" (arranging data without the library under test).</summary>
    public async Task<int> InsertRawAsync(string table, IReadOnlyDictionary<string, string> literals, CancellationToken cancellationToken)
    {
        var columns = string.Join(", ", literals.Keys.Select(Q));
        var values = string.Join(", ", literals.Values);
        var sql = IsSqlServer
            ? $"INSERT INTO {Q(table)} ({columns}) OUTPUT INSERTED.{Q("Id")} VALUES ({values})"
            : $"INSERT INTO {Q(table)} ({columns}) VALUES ({values}) RETURNING {Q("Id")}";
        return Convert.ToInt32(await ScalarAsync(sql, cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    protected virtual void EnsureAvailable()
    {
    }

    internal static async Task RunScriptAsync(DbConnection connection, string script)
    {
        var batches = script.Replace("\r\n", "\n").Split("\nGO\n", StringSplitOptions.RemoveEmptyEntries);
        foreach (var batch in batches)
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

/// <summary>PostgreSQL via Testcontainers (<c>postgres:15</c>, or <c>EFMICRO_PG_IMAGE</c>).</summary>
public sealed class PostgreSqlSpecFixture : SpecFixture
{
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("EFMICRO_PG_IMAGE") ?? "postgres:15").Build();

    private NpgsqlDataSource? _dataSource;

    public override ProviderKind Provider => ProviderKind.PostgreSql;

    public override string ConnectionString => _container.GetConnectionString();

    public NpgsqlDataSource DataSource => _dataSource ?? throw new InvalidOperationException("The fixture is not initialized.");

    public override async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _dataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var connection = await _dataSource.OpenConnectionAsync();
        await RunScriptAsync(connection, SpecSchema.PostgreSql);
    }

    public override MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        => builder.UseNpgsql(DataSource);

    public override MicroContextOptionsBuilder UseConnectionString(MicroContextOptionsBuilder builder, string connectionString)
        => builder.UseNpgsql(connectionString);

    public override MicroContextOptionsBuilder UseConnection(MicroContextOptionsBuilder builder, DbConnection connection)
        => builder.UseNpgsql(connection);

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

/// <summary>
/// SQL Server via Testcontainers, only when <c>EFMICRO_SQLSERVER=1</c> (the image is x64-only). Otherwise every test
/// that asks for a context or connection is skipped with <see cref="SqlServerFixture.SkipReason"/>.
/// </summary>
public sealed class SqlServerSpecFixture : SpecFixture
{
    private MsSqlContainer? _container;
    private string? _connectionString;

    public override ProviderKind Provider => ProviderKind.SqlServer;

    public override string ConnectionString
    {
        get
        {
            EnsureAvailable();
            return _connectionString!;
        }
    }

    public override async ValueTask InitializeAsync()
    {
        if (!SqlServerFixture.IsEnabled)
        {
            return;
        }

        _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await _container.StartAsync();
        await using (var master = new SqlConnection(_container.GetConnectionString()))
        {
            await master.OpenAsync();
            await using var create = master.CreateCommand();
            create.CommandText = "CREATE DATABASE [EfMicroSpec]";
            await create.ExecuteNonQueryAsync();
        }

        _connectionString = new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = "EfMicroSpec" }.ConnectionString;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await RunScriptAsync(connection, SpecSchema.SqlServer);
    }

    public override MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        => builder.UseSqlServer(ConnectionString);

    public override MicroContextOptionsBuilder UseConnectionString(MicroContextOptionsBuilder builder, string connectionString)
        => builder.UseSqlServer(connectionString);

    public override MicroContextOptionsBuilder UseConnection(MicroContextOptionsBuilder builder, DbConnection connection)
        => builder.UseSqlServer(connection);

    public override DbConnection CreateConnection() => new SqlConnection(ConnectionString);

    public override async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    protected override void EnsureAvailable() => Assert.SkipUnless(SqlServerFixture.IsEnabled, SqlServerFixture.SkipReason);
}

[CollectionDefinition(Name)]
public sealed class PostgreSqlSpecCollection : ICollectionFixture<PostgreSqlSpecFixture>
{
    public const string Name = "Spec.PostgreSql";
}

[CollectionDefinition(Name)]
public sealed class SqlServerSpecCollection : ICollectionFixture<SqlServerSpecFixture>
{
    public const string Name = "Spec.SqlServer";
}
