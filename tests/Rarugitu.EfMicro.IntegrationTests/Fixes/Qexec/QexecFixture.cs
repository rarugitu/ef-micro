using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexec;

/// <summary>A database with the qexec tables and seed rows (<see cref="QxSeed"/>), shared by the qexec tests of one provider.</summary>
public abstract class QexecFixture : IAsyncLifetime
{
    public abstract bool IsSqlServer { get; }

    public abstract ValueTask InitializeAsync();

    public abstract ValueTask DisposeAsync();

    protected abstract MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        where TContext : MicroContext;

    protected virtual void EnsureAvailable()
    {
    }

    public QxShopDb Shop(ILoggerFactory? loggerFactory = null) => new(Options<QxShopDb>(loggerFactory));

    public QxShapesDb Shapes() => new(Options<QxShapesDb>(null));

    private MicroContextOptions<TContext> Options<TContext>(ILoggerFactory? loggerFactory)
        where TContext : MicroContext
    {
        EnsureAvailable();
        var builder = UseProvider(new MicroContextOptionsBuilder<TContext>());
        if (loggerFactory is not null)
        {
            builder.UseLoggerFactory(loggerFactory);
        }

        return builder.Options;
    }

    /// <summary>The schema and seed rows for one provider.</summary>
    protected string Script()
    {
        string Q(string name) => IsSqlServer ? $"[{name}]" : $"\"{name}\"";
        var text = IsSqlServer ? "nvarchar(100)" : "text";
        var sql = new StringBuilder();
        sql.AppendLine($"CREATE TABLE {Q("QxCustomers")} ({Q("Id")} int PRIMARY KEY, {Q("Name")} {text} NOT NULL, {Q("Tier")} int NOT NULL);");
        sql.AppendLine($"CREATE TABLE {Q("QxOrders")} ({Q("Id")} int PRIMARY KEY, {Q("CustomerId")} int NOT NULL REFERENCES {Q("QxCustomers")}, {Q("Qty")} int NOT NULL, "
                       + $"{Q("Status")} int NOT NULL, {Q("Small")} smallint NOT NULL, {Q("Big")} bigint NULL, {Q("Day")} date NOT NULL);");
        sql.AppendLine($"CREATE TABLE {Q("QxLines")} ({Q("Id")} int PRIMARY KEY, {Q("OrderId")} int NOT NULL REFERENCES {Q("QxOrders")}, {Q("Sku")} {text} NOT NULL, {Q("Qty")} int NOT NULL);");
        sql.AppendLine($"CREATE TABLE {Q("QxNotes")} ({Q("Id")} int PRIMARY KEY, {Q("CustomerId")} int NOT NULL REFERENCES {Q("QxCustomers")}, {Q("Text")} {text} NOT NULL);");
        foreach (var c in QxSeed.Customers)
        {
            sql.AppendLine($"INSERT INTO {Q("QxCustomers")} VALUES ({c.Id}, '{c.Name}', {c.Tier});");
        }

        foreach (var o in QxSeed.Orders)
        {
            var big = o.Big is { } b ? b.ToString(CultureInfo.InvariantCulture) : "NULL";
            sql.AppendLine($"INSERT INTO {Q("QxOrders")} VALUES ({o.Id}, {o.CustomerId}, {o.Qty}, {(int)o.Status}, {o.Small}, {big}, '{o.Day:yyyy-MM-dd}');");
        }

        foreach (var l in QxSeed.Lines)
        {
            sql.AppendLine($"INSERT INTO {Q("QxLines")} VALUES ({l.Id}, {l.OrderId}, '{l.Sku}', {l.Qty});");
        }

        foreach (var n in QxSeed.Notes)
        {
            sql.AppendLine($"INSERT INTO {Q("QxNotes")} VALUES ({n.Id}, {n.CustomerId}, '{n.Text}');");
        }

        foreach (var shape in QxSeed.ShapeNames)
        {
            var parents = Q($"Qx{shape}Parents");
            var kids = Q($"Qx{shape}Kids");
            sql.AppendLine($"CREATE TABLE {parents} ({Q("Id")} int PRIMARY KEY);");
            sql.AppendLine($"CREATE TABLE {kids} ({Q("Id")} int PRIMARY KEY, {Q("ParentId")} int NOT NULL REFERENCES {parents});");
            foreach (var (parent, kidIds) in QxSeed.Shapes)
            {
                sql.AppendLine($"INSERT INTO {parents} VALUES ({parent});");
                foreach (var kid in kidIds)
                {
                    sql.AppendLine($"INSERT INTO {kids} VALUES ({kid}, {parent});");
                }
            }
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

public sealed class PostgreSqlQexecFixture : QexecFixture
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

    protected override MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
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

/// <summary>SQL Server, only when <c>EFMICRO_SQLSERVER=1</c>; otherwise every test that asks for a context is skipped.</summary>
public sealed class SqlServerQexecFixture : QexecFixture
{
    private MsSqlContainer? _container;
    private string? _connectionString;

    public override bool IsSqlServer => true;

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
            await RunAsync(master, "CREATE DATABASE [EfMicroQexec]");
        }

        _connectionString = new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = "EfMicroQexec" }.ConnectionString;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await RunAsync(connection, Script());
    }

    protected override MicroContextOptionsBuilder<TContext> UseProvider<TContext>(MicroContextOptionsBuilder<TContext> builder)
        => builder.UseSqlServer(_connectionString!);

    protected override void EnsureAvailable() => Assert.SkipUnless(SqlServerFixture.IsEnabled, SqlServerFixture.SkipReason);

    public override async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class PostgreSqlQexecCollection : ICollectionFixture<PostgreSqlQexecFixture>
{
    public const string Name = "Fixes.Qexec.PostgreSql";
}

[CollectionDefinition(Name)]
public sealed class SqlServerQexecCollection : ICollectionFixture<SqlServerQexecFixture>
{
    public const string Name = "Fixes.Qexec.SqlServer";
}
