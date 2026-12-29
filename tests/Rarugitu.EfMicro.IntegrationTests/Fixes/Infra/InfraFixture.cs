using System.Data.Common;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Infra;

public class InfraGroup
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public List<InfraItem> Items { get; set; } = [];
}

public class InfraItem
{
    public int Id { get; set; }

    public int GroupId { get; set; }

    public InfraGroup? Group { get; set; }

    public string Name { get; set; } = "";

    public int Rank { get; set; }
}

/// <summary>
/// A <see cref="DateTime"/> column: <c>timestamp with time zone</c> on PostgreSQL (instants, UTC only, D-23), <c>datetime2</c>
/// on SQL Server (wall-clock values, Kind ignored).
/// </summary>
public class InfraStamp
{
    public int Id { get; set; }

    public DateTime At { get; set; }
}

/// <summary>Mapped to a table that does not exist: its queries fail in the database.</summary>
public class InfraGhost
{
    public int Id { get; set; }
}

public sealed class InfraDb(MicroContextOptions<InfraDb> options) : MicroContext(options)
{
    public MicroSet<InfraGroup> InfraGroups { get; set; } = null!;

    public MicroSet<InfraItem> InfraItems { get; set; } = null!;

    public MicroSet<InfraGhost> InfraGhosts { get; set; } = null!;
}

/// <summary>The same tables, for the cache tests (A-2): its pipeline's caches are made small.</summary>
public sealed class InfraEvictionDb(MicroContextOptions<InfraEvictionDb> options) : MicroContext(options)
{
    public MicroSet<InfraGroup> InfraGroups { get; set; } = null!;

    public MicroSet<InfraItem> InfraItems { get; set; } = null!;
}

/// <summary>The stamps, for the constant cache key tests (S-5, A-2): its pipeline's caches are reset per scenario.</summary>
public sealed class InfraStampDb(MicroContextOptions<InfraStampDb> options) : MicroContext(options)
{
    public MicroSet<InfraStamp> InfraStamps { get; set; } = null!;
}

public enum InfraStatus
{
    Open,
    Secret,
    Public,
}

/// <summary>A tenant's row with enums stored as text and as numbers, for the query filter tests.</summary>
public class InfraDoc
{
    public int Id { get; set; }

    public int TenantId { get; set; }

    public InfraStatus Status { get; set; }

    public InfraStatus Level { get; set; }

    public InfraStatus? OptionalStatus { get; set; }

    public int? ParentId { get; set; }

    public InfraDoc? Parent { get; set; }
}

/// <summary>The rows of the infra tables, for LINQ to Objects comparisons.</summary>
public static class InfraSeed
{
    public static readonly IReadOnlyList<InfraGroup> Groups = [new() { Id = 1, Name = "red" }, new() { Id = 2, Name = "green" }, new() { Id = 3, Name = "blue" }];

    public static readonly IReadOnlyList<InfraItem> Items =
        [.. Enumerable.Range(1, 30).Select(i => new InfraItem { Id = i, GroupId = 1 + (i % 3), Name = $"item{i}", Rank = i * 7 % 11 })];

    /// <summary>The parent of document 2 belongs to another tenant.</summary>
    public static readonly IReadOnlyList<InfraDoc> Docs =
    [
        Doc(1, 1, InfraStatus.Open, null),
        Doc(2, 1, InfraStatus.Secret, 3),
        Doc(3, 2, InfraStatus.Public, null),
        Doc(4, 1, InfraStatus.Public, null),
        Doc(5, 1, InfraStatus.Open, 4),
        Doc(6, 2, InfraStatus.Open, 4),
    ];

    private static InfraDoc Doc(int id, int tenant, InfraStatus status, int? parent)
        => new() { Id = id, TenantId = tenant, Status = status, Level = status, OptionalStatus = id % 2 == 0 ? status : null, ParentId = parent };

    /// <summary>Ten stamps an hour apart, from 2026-03-01 00:00 UTC.</summary>
    public static readonly IReadOnlyList<InfraStamp> Stamps =
        [.. Enumerable.Range(1, 10).Select(i => new InfraStamp { Id = i, At = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(i - 1) })];
}

/// <summary>
/// One database per provider with the tables of the "infra" fixes (A-2 caches, A-5 diagnostics and API), shared by the
/// test classes of the area.
/// </summary>
public abstract class InfraFixture : IAsyncLifetime
{
    public abstract bool IsSqlServer { get; }

    /// <summary>The OpenTelemetry <c>db.system.name</c> of the provider.</summary>
    public string DbSystem => IsSqlServer ? "microsoft.sql_server" : "postgresql";

    public abstract ValueTask InitializeAsync();

    public abstract ValueTask DisposeAsync();

    public abstract MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        where TContext : MicroContext;

    /// <summary>Skips the test when the provider's database is not available (SQL Server runs only in CI).</summary>
    public virtual void EnsureAvailable()
    {
    }

    public MicroContextOptions<TContext> Options<TContext>(Action<MicroContextOptionsBuilder<TContext>>? configure = null)
        where TContext : MicroContext
    {
        EnsureAvailable();
        var builder = UseProvider(new MicroContextOptionsBuilder<TContext>());
        configure?.Invoke(builder);
        return builder.Options;
    }

    public InfraDb Db(ILoggerFactory? loggerFactory = null)
        => new(Options<InfraDb>(b =>
        {
            if (loggerFactory is not null)
            {
                b.UseLoggerFactory(loggerFactory);
            }
        }));

    /// <summary>The schema and seed rows for one provider.</summary>
    protected string Script()
    {
        string Q(string name) => IsSqlServer ? $"[{name}]" : $"\"{name}\"";
        var text = IsSqlServer ? "nvarchar(100)" : "text";
        var sql = new StringBuilder();
        sql.AppendLine($"CREATE TABLE {Q("InfraGroups")} ({Q("Id")} int PRIMARY KEY, {Q("Name")} {text} NOT NULL);");
        sql.AppendLine($"CREATE TABLE {Q("InfraItems")} ({Q("Id")} int PRIMARY KEY, {Q("GroupId")} int NOT NULL REFERENCES {Q("InfraGroups")}, "
                       + $"{Q("Name")} {text} NOT NULL, {Q("Rank")} int NOT NULL);");
        sql.AppendLine($"CREATE TABLE {Q("InfraStamps")} ({Q("Id")} int PRIMARY KEY, {Q("At")} {(IsSqlServer ? "datetime2" : "timestamp with time zone")} NOT NULL);");
        foreach (var s in InfraSeed.Stamps)
        {
            sql.AppendLine($"INSERT INTO {Q("InfraStamps")} VALUES ({s.Id}, '{s.At:yyyy-MM-dd HH:mm:ss}{(IsSqlServer ? "" : "+00")}');");
        }

        foreach (var g in InfraSeed.Groups)
        {
            sql.AppendLine($"INSERT INTO {Q("InfraGroups")} VALUES ({g.Id}, '{g.Name}');");
        }

        foreach (var i in InfraSeed.Items)
        {
            sql.AppendLine($"INSERT INTO {Q("InfraItems")} VALUES ({i.Id}, {i.GroupId}, '{i.Name}', {i.Rank});");
        }

        sql.AppendLine($"CREATE TABLE {Q("InfraDocs")} ({Q("Id")} int PRIMARY KEY, {Q("TenantId")} int NOT NULL, {Q("Status")} {text} NOT NULL, "
                       + $"{Q("Level")} int NOT NULL, {Q("OptionalStatus")} {text} NULL, {Q("ParentId")} int NULL);");
        foreach (var d in InfraSeed.Docs)
        {
            sql.AppendLine($"INSERT INTO {Q("InfraDocs")} VALUES ({d.Id}, {d.TenantId}, '{d.Status}', {(int)d.Level}, "
                           + $"{(d.OptionalStatus is { } optional ? $"'{optional}'" : "NULL")}, {d.ParentId?.ToString() ?? "NULL"});");
        }

        return sql.ToString();
    }

    protected static async Task RunAsync(DbConnection connection, string script)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = script;
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class PostgreSqlInfraFixture : InfraFixture
{
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder(Environment.GetEnvironmentVariable("EFMICRO_PG_IMAGE") ?? "postgres:15").Build();

    private NpgsqlDataSource? _dataSource;

    public override bool IsSqlServer => false;

    public override async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _dataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var connection = await _dataSource.OpenConnectionAsync();
        await RunAsync(connection, Script());
    }

    public override MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        => builder.UseNpgsql(_dataSource!);

    public override async ValueTask DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}

/// <summary>SQL Server, only when <c>EFMICRO_SQLSERVER=1</c> or <c>EFMICRO_SQLSERVER_CONNECTION</c>; otherwise every test that asks for a context is skipped.</summary>
public sealed class SqlServerInfraFixture : InfraFixture
{
    private SqlServerTestDatabase? _database;
    private string? _connectionString;

    public override bool IsSqlServer => true;

    public override async ValueTask InitializeAsync()
    {
        if (!SqlServerFixture.IsEnabled)
        {
            return;
        }

        _database = await SqlServerTestDatabase.CreateAsync("EfMicroInfra");
        _connectionString = _database.ConnectionString;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await RunAsync(connection, Script());
    }

    public override MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
    {
        EnsureAvailable();
        return builder.UseSqlServer(_connectionString!);
    }

    public override void EnsureAvailable() => Assert.SkipUnless(SqlServerFixture.IsEnabled, SqlServerFixture.SkipReason);

    public override async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class PostgreSqlInfraCollection : ICollectionFixture<PostgreSqlInfraFixture>
{
    public const string Name = "Fixes.Infra.PostgreSql";
}

[CollectionDefinition(Name)]
public sealed class SqlServerInfraCollection : ICollectionFixture<SqlServerInfraFixture>
{
    public const string Name = "Fixes.Infra.SqlServer";
}
