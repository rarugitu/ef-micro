using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Testcontainers.PostgreSql;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// Query-structure fixes (Q-1, Q-3, Q-9, Q-10): a small customer/order/shipper domain. Every test compares the database
// result with the same LINQ query over the seed data in memory (QshapeSeed).

public class QsCustomer
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public int Tier { get; set; }

    public string? Email { get; set; }

    public List<QsOrder> Orders { get; set; } = [];
}

public class QsOrder
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public QsCustomer Customer { get; set; } = null!;

    public int? ShipperId { get; set; }

    public QsShipper? Shipper { get; set; }

    public decimal Total { get; set; }

    public string? Note { get; set; }
}

public class QsShipper
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

public sealed class QsDb(MicroContextOptions<QsDb> options) : MicroContext(options)
{
    public MicroSet<QsCustomer> QsCustomers { get; set; } = null!;

    public MicroSet<QsOrder> QsOrders { get; set; } = null!;

    public MicroSet<QsShipper> QsShippers { get; set; } = null!;

    public MicroSet<QsItem> QsItems { get; set; } = null!;

    public MicroSet<QsPart> QsParts { get; set; } = null!;

    public MicroSet<QsDoc> QsDocs { get; set; } = null!;

    public MicroSet<QsPage> QsPages { get; set; } = null!;

    public MicroSet<QsTwin> QsTwins { get; set; } = null!;

    public MicroSet<QsPair> QsPairs { get; set; } = null!;

    public MicroSet<QsStored> QsStored { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<QsOrder>().Property(o => o.Total).HasPrecision(18, 2);
        QsShapes.Configure(modelBuilder);
    }
}

/// <summary>The seed rows, wired with navigations, for LINQ to Objects comparisons.</summary>
public static class QshapeSeed
{
    public static readonly QsShipper[] Shippers =
    [
        new() { Id = 1, Name = "DHL" },
        new() { Id = 2, Name = "UPS" },
        new() { Id = 3, Name = "FedEx" },
    ];

    public static readonly QsCustomer[] Customers =
    [
        new() { Id = 1, Name = "Alice", Tier = 1, Email = "a@x" },
        new() { Id = 2, Name = "Bob", Tier = 2, Email = null },
        new() { Id = 3, Name = "Carol", Tier = 1, Email = "c@x" },
        new() { Id = 4, Name = "Dave", Tier = 3, Email = null },
        new() { Id = 5, Name = "Eve", Tier = 2, Email = "e@x" },
    ];

    // Customer 3 has only NULL shippers, customer 4 has no orders.
    public static readonly QsOrder[] Orders =
    [
        new() { Id = 1, CustomerId = 1, ShipperId = 1, Total = 10m, Note = "a" },
        new() { Id = 2, CustomerId = 1, ShipperId = 2, Total = 20m, Note = null },
        new() { Id = 3, CustomerId = 1, ShipperId = null, Total = 30m, Note = "b" },
        new() { Id = 4, CustomerId = 2, ShipperId = 1, Total = 40m, Note = null },
        new() { Id = 5, CustomerId = 2, ShipperId = 1, Total = 50m, Note = "a" },
        new() { Id = 6, CustomerId = 3, ShipperId = null, Total = 60m, Note = null },
        new() { Id = 7, CustomerId = 3, ShipperId = null, Total = 70m, Note = null },
        new() { Id = 8, CustomerId = 5, ShipperId = 2, Total = 80m, Note = "c" },
    ];

    static QshapeSeed()
    {
        foreach (var order in Orders)
        {
            order.Customer = Customers.Single(c => c.Id == order.CustomerId);
            order.Customer.Orders.Add(order);
            order.Shipper = Shippers.SingleOrDefault(s => s.Id == order.ShipperId);
        }
    }

    public static string Script(bool sqlServer)
    {
        string Q(string name) => sqlServer ? $"[{name}]" : $"\"{name}\"";
        var text = sqlServer ? "nvarchar(100)" : "text";
        var shippers = string.Join(", ", Shippers.Select(s => $"({s.Id}, '{s.Name}')"));
        var customers = string.Join(", ", Customers.Select(c => $"({c.Id}, '{c.Name}', {c.Tier}, {(c.Email is null ? "NULL" : $"'{c.Email}'")})"));
        var orders = string.Join(", ", Orders.Select(o =>
            $"({o.Id}, {o.CustomerId}, {(o.ShipperId is { } s ? s.ToString(System.Globalization.CultureInfo.InvariantCulture) : "NULL")}, "
            + $"{o.Total.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {(o.Note is null ? "NULL" : $"'{o.Note}'")})"));
        return $"""
            CREATE TABLE {Q("QsShippers")} ({Q("Id")} int NOT NULL PRIMARY KEY, {Q("Name")} {text} NOT NULL);
            CREATE TABLE {Q("QsCustomers")} ({Q("Id")} int NOT NULL PRIMARY KEY, {Q("Name")} {text} NOT NULL, {Q("Tier")} int NOT NULL, {Q("Email")} {text} NULL);
            CREATE TABLE {Q("QsOrders")} (
                {Q("Id")} int NOT NULL PRIMARY KEY,
                {Q("CustomerId")} int NOT NULL REFERENCES {Q("QsCustomers")} ({Q("Id")}),
                {Q("ShipperId")} int NULL REFERENCES {Q("QsShippers")} ({Q("Id")}),
                {Q("Total")} decimal(18,2) NOT NULL,
                {Q("Note")} {text} NULL);
            INSERT INTO {Q("QsShippers")} ({Q("Id")}, {Q("Name")}) VALUES {shippers};
            INSERT INTO {Q("QsCustomers")} ({Q("Id")}, {Q("Name")}, {Q("Tier")}, {Q("Email")}) VALUES {customers};
            INSERT INTO {Q("QsOrders")} ({Q("Id")}, {Q("CustomerId")}, {Q("ShipperId")}, {Q("Total")}, {Q("Note")}) VALUES {orders};
            """;
    }
}

public abstract class QshapeFixture : IAsyncLifetime
{
    public abstract bool IsSqlServer { get; }

    public abstract QsDb Create(Action<MicroContextOptionsBuilder<QsDb>>? configure = null);

    public abstract ValueTask InitializeAsync();

    public abstract ValueTask DisposeAsync();

    protected static async Task RunAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class PostgreSqlQshapeFixture : QshapeFixture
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
        await RunAsync(connection, QshapeSeed.Script(sqlServer: false));
        await RunAsync(connection, QsShapes.Script(sqlServer: false));
        await using var db = Create();
        await QsShapes.SeedAsync(db);
    }

    public override QsDb Create(Action<MicroContextOptionsBuilder<QsDb>>? configure = null)
    {
        var builder = new MicroContextOptionsBuilder<QsDb>().UseNpgsql(_dataSource!);
        configure?.Invoke(builder);
        return new QsDb(builder.Options);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}

/// <summary>SQL Server, only when <c>EFMICRO_SQLSERVER=1</c> or <c>EFMICRO_SQLSERVER_CONNECTION</c> (CI); otherwise the tests are skipped.</summary>
public sealed class SqlServerQshapeFixture : QshapeFixture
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

        _database = await SqlServerTestDatabase.CreateAsync("EfMicroQshape");
        _connectionString = _database.ConnectionString;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await RunAsync(connection, QshapeSeed.Script(sqlServer: true));
        await RunAsync(connection, QsShapes.Script(sqlServer: true));
        await using var db = Create();
        await QsShapes.SeedAsync(db);
    }

    public override QsDb Create(Action<MicroContextOptionsBuilder<QsDb>>? configure = null)
    {
        Assert.SkipUnless(SqlServerFixture.IsEnabled, SqlServerFixture.SkipReason);
        var builder = new MicroContextOptionsBuilder<QsDb>().UseSqlServer(_connectionString!);
        configure?.Invoke(builder);
        return new QsDb(builder.Options);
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
public sealed class PostgreSqlQshapeCollection : ICollectionFixture<PostgreSqlQshapeFixture>
{
    public const string Name = "Fixes.Qshape.PostgreSql";
}

[CollectionDefinition(Name)]
public sealed class SqlServerQshapeCollection : ICollectionFixture<SqlServerQshapeFixture>
{
    public const string Name = "Fixes.Qshape.SqlServer";
}

/// <summary>Contexts that only render SQL (<c>ToQueryString</c>), for SQL text checks without a database.</summary>
public static class QshapeSqlOnly
{
    public static QsDb PostgreSql() => new(new MicroContextOptionsBuilder<QsDb>().UseNpgsql("Host=localhost;Database=none").Options);

    public static QsDb SqlServer() => new(new MicroContextOptionsBuilder<QsDb>().UseSqlServer("Server=localhost;Database=none").Options);
}
