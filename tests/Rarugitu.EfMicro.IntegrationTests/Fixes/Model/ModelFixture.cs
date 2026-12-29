using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>
/// A database with the tables of the model-area fix tests (<see cref="ModelSchema"/>), shared by every test of one
/// provider. Tests mark the rows they write with a unique value, so they never see each other's data.
/// </summary>
public abstract class ModelFixture : IAsyncLifetime
{
    public abstract ProviderKind Provider { get; }

    public bool IsSqlServer => Provider == ProviderKind.SqlServer;

    public abstract ValueTask InitializeAsync();

    public abstract ValueTask DisposeAsync();

    public abstract MicroContextOptions<TContext> Options<TContext>()
        where TContext : MicroContext;

    public abstract DbConnection CreateConnection();

    /// <summary>Quotes an identifier for raw SQL.</summary>
    public string Q(string identifier) => IsSqlServer ? $"[{identifier}]" : $"\"{identifier}\"";

    public async Task<object?> ScalarAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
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

    protected static async Task RunScriptAsync(DbConnection connection, string script)
    {
        foreach (var statement in script.Split(";\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }
}

public sealed class PostgreSqlModelFixture : ModelFixture
{
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("EFMICRO_PG_IMAGE") ?? "postgres:15").Build();

    private NpgsqlDataSource? _dataSource;

    public override ProviderKind Provider => ProviderKind.PostgreSql;

    public override async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _dataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var connection = await _dataSource.OpenConnectionAsync();
        await RunScriptAsync(connection, ModelSchema.PostgreSql);
    }

    public override MicroContextOptions<TContext> Options<TContext>() => new MicroContextOptionsBuilder<TContext>().UseNpgsql(_dataSource!).Options;

    public override DbConnection CreateConnection() => _dataSource!.CreateConnection();

    public override async ValueTask DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}

/// <summary>SQL Server, only when <c>EFMICRO_SQLSERVER=1</c> or <c>EFMICRO_SQLSERVER_CONNECTION</c>; otherwise every test is skipped.</summary>
public sealed class SqlServerModelFixture : ModelFixture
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

        _database = await SqlServerTestDatabase.CreateAsync("EfMicroModelFixes");
        _connectionString = _database.ConnectionString;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await RunScriptAsync(connection, ModelSchema.SqlServer);
    }

    public override MicroContextOptions<TContext> Options<TContext>()
    {
        Assert.SkipUnless(SqlServerFixture.IsEnabled, SqlServerFixture.SkipReason);
        return new MicroContextOptionsBuilder<TContext>().UseSqlServer(_connectionString!).Options;
    }

    public override DbConnection CreateConnection()
    {
        Assert.SkipUnless(SqlServerFixture.IsEnabled, SqlServerFixture.SkipReason);
        return new SqlConnection(_connectionString);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class PostgreSqlModelCollection : ICollectionFixture<PostgreSqlModelFixture>
{
    public const string Name = "Fixes.Model.PostgreSql";
}

[CollectionDefinition(Name)]
public sealed class SqlServerModelCollection : ICollectionFixture<SqlServerModelFixture>
{
    public const string Name = "Fixes.Model.SqlServer";
}

/// <summary>The tables of the model-area fix tests. Statements end with <c>;</c> and a line break.</summary>
internal static class ModelSchema
{
    public const string PostgreSql = """
        CREATE TABLE "mf_tenant_orders" ("Id" serial PRIMARY KEY, "TenantId" int NOT NULL, "Name" text NOT NULL);
        CREATE TABLE "mf_memberships" ("Id" serial PRIMARY KEY, "UserId" int NOT NULL, "TenantId" int NOT NULL);
        CREATE TABLE "mf_invoices" ("Id" serial PRIMARY KEY, "Code" text NOT NULL, "Version" int NOT NULL);
        CREATE TABLE "mf_people" ("Id" serial PRIMARY KEY, "First" text NOT NULL, "Last" text NOT NULL);
        CREATE TABLE "mf_flags" ("Id" serial PRIMARY KEY, "Marker" text NOT NULL, "Flag" text NOT NULL, "Status" text NOT NULL, "Active" integer NOT NULL DEFAULT 0, "Perms" text NOT NULL DEFAULT 'None', "Note" text NULL);
        CREATE TABLE "mf_kinds" ("Id" text PRIMARY KEY, "Name" text NOT NULL);
        CREATE TABLE "mf_kind_parts" ("Id" serial PRIMARY KEY, "KindId" text NULL);
        CREATE TABLE "mf_text_guids" ("Id" text PRIMARY KEY, "Name" text NOT NULL);
        CREATE TABLE "mf_players" ("Id" serial PRIMARY KEY, "Name" text NOT NULL, "Score" int NULL, "Tags" text NULL);
        CREATE TABLE "mf_byte_guids" ("Id" bytea PRIMARY KEY, "Name" text NOT NULL);

        """;

    public const string SqlServer = """
        CREATE TABLE [mf_tenant_orders] ([Id] int IDENTITY PRIMARY KEY, [TenantId] int NOT NULL, [Name] nvarchar(200) NOT NULL);
        CREATE TABLE [mf_memberships] ([Id] int IDENTITY PRIMARY KEY, [UserId] int NOT NULL, [TenantId] int NOT NULL);
        CREATE TABLE [mf_invoices] ([Id] int IDENTITY PRIMARY KEY, [Code] nvarchar(100) NOT NULL, [Version] int NOT NULL);
        CREATE TABLE [mf_people] ([Id] int IDENTITY PRIMARY KEY, [First] nvarchar(100) NOT NULL, [Last] nvarchar(100) NOT NULL);
        CREATE TABLE [mf_flags] ([Id] int IDENTITY PRIMARY KEY, [Marker] nvarchar(100) NOT NULL, [Flag] nvarchar(20) NOT NULL, [Status] nvarchar(20) NOT NULL, [Active] int NOT NULL DEFAULT 0, [Perms] nvarchar(50) NOT NULL DEFAULT 'None', [Note] nvarchar(100) NULL);
        CREATE TABLE [mf_kinds] ([Id] varchar(20) PRIMARY KEY, [Name] nvarchar(100) NOT NULL);
        CREATE TABLE [mf_kind_parts] ([Id] int IDENTITY PRIMARY KEY, [KindId] varchar(20) NULL);
        CREATE TABLE [mf_text_guids] ([Id] varchar(36) PRIMARY KEY, [Name] nvarchar(100) NOT NULL);
        CREATE TABLE [mf_players] ([Id] int IDENTITY PRIMARY KEY, [Name] nvarchar(100) NOT NULL, [Score] int NULL, [Tags] nvarchar(100) NULL);
        CREATE TABLE [mf_byte_guids] ([Id] varbinary(16) PRIMARY KEY, [Name] nvarchar(100) NOT NULL);

        """;
}
