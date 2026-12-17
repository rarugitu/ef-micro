using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Tx;

/// <summary>A row with a unique name: inserting a duplicate name fails in the database.</summary>
public class TxFixItem
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public int Counter { get; set; }
}

/// <summary>A row whose INSERT trigger sleeps 0.5 s, so an insert is still running when the test acts.</summary>
public class TxFixSlow
{
    public int Id { get; set; }

    public required string Name { get; set; }
}

/// <summary>A row whose unique Code is checked only at commit on PostgreSQL (DEFERRABLE INITIALLY DEFERRED).</summary>
public class TxFixDeferred
{
    public int Id { get; set; }

    public required string Code { get; set; }
}

public sealed class TxFixDb(MicroContextOptions<TxFixDb> options) : MicroContext(options)
{
    public MicroSet<TxFixItem> TxFixItems { get; set; } = null!;

    public MicroSet<TxFixDeferred> TxFixDeferreds { get; set; } = null!;

    public MicroSet<TxFixSlow> TxFixSlows { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<TxFixSlow>().HasTrigger("TR_TxFixSlows_Sleep");
}

/// <summary>The database of the transaction fixes (tx area), one per provider and test run.</summary>
public abstract class TxFixFixture : IAsyncLifetime
{
    public abstract ProviderKind Provider { get; }

    public bool IsSqlServer => Provider == ProviderKind.SqlServer;

    public abstract string ConnectionString { get; }

    public abstract ValueTask InitializeAsync();

    public abstract ValueTask DisposeAsync();

    /// <summary>Applies the provider through its default entry point (a data source on PostgreSQL, a connection string on SQL Server).</summary>
    public abstract MicroContextOptionsBuilder UseProvider(MicroContextOptionsBuilder builder);

    public abstract MicroContextOptionsBuilder UseConnectionString(MicroContextOptionsBuilder builder, string connectionString);

    public abstract MicroContextOptionsBuilder UseConnection(MicroContextOptionsBuilder builder, DbConnection connection);

    /// <summary>A new, closed ADO.NET connection.</summary>
    public abstract DbConnection CreateConnection();

    /// <summary>The connection string with <c>Enlist=false</c>.</summary>
    public abstract string NonEnlistingConnectionString { get; }

    public TxFixDb Db(Action<MicroContextOptionsBuilder<TxFixDb>>? configure = null)
    {
        EnsureAvailable();
        var builder = new MicroContextOptionsBuilder<TxFixDb>();
        UseProvider(builder);
        configure?.Invoke(builder);
        return new TxFixDb(builder.Options);
    }

    public TxFixDb DbWithConnectionString(string connectionString)
    {
        EnsureAvailable();
        var builder = new MicroContextOptionsBuilder<TxFixDb>();
        UseConnectionString(builder, connectionString);
        return new TxFixDb(builder.Options);
    }

    public TxFixDb DbWithConnection(DbConnection connection)
    {
        EnsureAvailable();
        var builder = new MicroContextOptionsBuilder<TxFixDb>();
        UseConnection(builder, connection);
        return new TxFixDb(builder.Options);
    }

    public string Q(string identifier) => IsSqlServer ? $"[{identifier}]" : $"\"{identifier}\"";

    public async Task<long> CountAsync(string sql)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Rows of <c>TxFixItems</c> whose name starts with <paramref name="prefix"/>, counted outside any transaction.</summary>
    public Task<long> CountItemsAsync(string prefix)
        => CountAsync($"SELECT COUNT(*) FROM {Q("TxFixItems")} WHERE {Q("Name")} LIKE '{prefix}%'");

    public Task<long> CountSlowsAsync(string prefix)
        => CountAsync($"SELECT COUNT(*) FROM {Q("TxFixSlows")} WHERE {Q("Name")} LIKE '{prefix}%'");

    protected virtual void EnsureAvailable()
    {
    }

    protected static async Task RunAsync(DbConnection connection, string[] batches)
    {
        foreach (var batch in batches)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            await command.ExecuteNonQueryAsync();
        }
    }
}

public sealed class PostgreSqlTxFixFixture : TxFixFixture
{
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("EFMICRO_PG_IMAGE") ?? "postgres:15").Build();

    private NpgsqlDataSource? _dataSource;

    public override ProviderKind Provider => ProviderKind.PostgreSql;

    public override string ConnectionString => _container.GetConnectionString();

    public override string NonEnlistingConnectionString => new NpgsqlConnectionStringBuilder(ConnectionString) { Enlist = false }.ConnectionString;

    public override async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _dataSource = NpgsqlDataSource.Create(ConnectionString);
        await using var connection = await _dataSource.OpenConnectionAsync();
        await RunAsync(connection,
        [
            """
            CREATE TABLE "TxFixItems" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "Name" text NOT NULL UNIQUE,
                "Counter" integer NOT NULL);
            CREATE TABLE "TxFixSlows" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "Name" text NOT NULL);
            CREATE TABLE "TxFixDeferreds" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "Code" text NOT NULL,
                CONSTRAINT "UQ_TxFixDeferreds_Code" UNIQUE ("Code") DEFERRABLE INITIALLY DEFERRED);
            CREATE FUNCTION tx_fix_sleep() RETURNS trigger AS $$ BEGIN PERFORM pg_sleep(0.5); RETURN NEW; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER "TR_TxFixSlows_Sleep" BEFORE INSERT ON "TxFixSlows" FOR EACH ROW EXECUTE FUNCTION tx_fix_sleep();
            """,
        ]);
    }

    public override MicroContextOptionsBuilder UseProvider(MicroContextOptionsBuilder builder) => builder.UseNpgsql(_dataSource!);

    public override MicroContextOptionsBuilder UseConnectionString(MicroContextOptionsBuilder builder, string connectionString) => builder.UseNpgsql(connectionString);

    public override MicroContextOptionsBuilder UseConnection(MicroContextOptionsBuilder builder, DbConnection connection) => builder.UseNpgsql(connection);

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

/// <summary>SQL Server, only when <c>EFMICRO_SQLSERVER=1</c> (CI); otherwise every test is skipped.</summary>
public sealed class SqlServerTxFixFixture : TxFixFixture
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

    public override string NonEnlistingConnectionString => new SqlConnectionStringBuilder(ConnectionString) { Enlist = false }.ConnectionString;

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
            await RunAsync(master, ["CREATE DATABASE [EfMicroTxFix]"]);
        }

        _connectionString = new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = "EfMicroTxFix" }.ConnectionString;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await RunAsync(connection,
        [
            """
            CREATE TABLE [TxFixItems] (
                [Id] int IDENTITY PRIMARY KEY,
                [Name] nvarchar(200) NOT NULL UNIQUE,
                [Counter] int NOT NULL);
            CREATE TABLE [TxFixSlows] (
                [Id] int IDENTITY PRIMARY KEY,
                [Name] nvarchar(200) NOT NULL);
            CREATE TABLE [TxFixDeferreds] (
                [Id] int IDENTITY PRIMARY KEY,
                [Code] nvarchar(200) NOT NULL UNIQUE);
            """,
            "CREATE TRIGGER [TR_TxFixSlows_Sleep] ON [TxFixSlows] AFTER INSERT AS WAITFOR DELAY '00:00:00.500';",
        ]);
    }

    public override MicroContextOptionsBuilder UseProvider(MicroContextOptionsBuilder builder) => builder.UseSqlServer(ConnectionString);

    public override MicroContextOptionsBuilder UseConnectionString(MicroContextOptionsBuilder builder, string connectionString) => builder.UseSqlServer(connectionString);

    public override MicroContextOptionsBuilder UseConnection(MicroContextOptionsBuilder builder, DbConnection connection) => builder.UseSqlServer(connection);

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
public sealed class PostgreSqlTxFixCollection : ICollectionFixture<PostgreSqlTxFixFixture>
{
    public const string Name = "Fixes.Tx.PostgreSql";
}

[CollectionDefinition(Name)]
public sealed class SqlServerTxFixCollection : ICollectionFixture<SqlServerTxFixFixture>
{
    public const string Name = "Fixes.Tx.SqlServer";
}

/// <summary>Helpers shared by the tx fix tests.</summary>
public abstract class TxFixTestBase(TxFixFixture fixture)
{
    protected TxFixFixture Fixture { get; } = fixture;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..12] + "-";

    protected static TxFixItem Item(string name, int counter = 0) => new() { Name = name, Counter = counter };
}
