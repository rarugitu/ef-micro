using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Rarugitu.EfMicro.NorthwindTests.Model;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Rarugitu.EfMicro.NorthwindTests.NorthwindDatabase))]

namespace Rarugitu.EfMicro.NorthwindTests;

/// <summary>
/// The Northwind database of each provider, one for the whole test run, filled from <see cref="NorthwindData"/>: the
/// objects the expected results are computed from. SQL Server needs <c>EFMICRO_SQLSERVER=1</c> or
/// <c>EFMICRO_SQLSERVER_CONNECTION</c>; otherwise its tests are skipped.
/// </summary>
public sealed class NorthwindDatabase : IAsyncLifetime
{
    private static NpgsqlDataSource? _postgreSql;
    private static SqlServerTestDatabase? _sqlServer;
    private static Exception? _sqlServerError;

    private PostgreSqlContainer? _container;

    public static NpgsqlDataSource PostgreSql => _postgreSql!;

    public static string SqlServer
    {
        get
        {
            Assert.SkipUnless(SqlServerEnabled, "SQL Server tests run only when EFMICRO_SQLSERVER=1 or EFMICRO_SQLSERVER_CONNECTION names a server.");
            return _sqlServerError is null
                ? _sqlServer!.ConnectionString
                : throw new InvalidOperationException("The SQL Server Northwind database could not be created.", _sqlServerError);
        }
    }

    private static bool SqlServerEnabled
        => Environment.GetEnvironmentVariable("EFMICRO_SQLSERVER") == "1" || SqlServerTestDatabase.ExternalServer is not null;

    public async ValueTask InitializeAsync() => await Task.WhenAll(StartPostgreSqlAsync(), TryStartSqlServerAsync());

    public async ValueTask DisposeAsync()
    {
        if (_postgreSql is not null)
        {
            await _postgreSql.DisposeAsync();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        if (_sqlServer is not null)
        {
            await _sqlServer.DisposeAsync();
        }
    }

    private async Task StartPostgreSqlAsync()
    {
        _container = new PostgreSqlBuilder(Environment.GetEnvironmentVariable("EFMICRO_PG_IMAGE") ?? "postgres:15").Build();
        await _container.StartAsync();
        _postgreSql = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var connection = await _postgreSql.OpenConnectionAsync();
        await SeedAsync(connection, sqlServer: false);
    }

    /// <summary>A server that can't be reached fails the SQL Server tests, not the PostgreSQL ones.</summary>
    private static async Task TryStartSqlServerAsync()
    {
        try
        {
            await StartSqlServerAsync();
        }
        catch (Exception e)
        {
            _sqlServerError = e;
        }
    }

    private static async Task StartSqlServerAsync()
    {
        if (!SqlServerEnabled)
        {
            return;
        }

        _sqlServer = await SqlServerTestDatabase.CreateAsync("EfMicroNorthwind");
        await using var connection = new SqlConnection(_sqlServer.ConnectionString);
        await connection.OpenAsync();

        // Readers of other test classes must not wait for the bulk update tests' transactions.
        await RunAsync(connection, "ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE");
        await SeedAsync(connection, sqlServer: true);
    }

    private static async Task SeedAsync(DbConnection connection, bool sqlServer)
    {
        var text = sqlServer ? "nvarchar" : "varchar";
        var dateTime = sqlServer ? "datetime2" : "timestamp without time zone";
        var boolean = sqlServer ? "bit" : "boolean";
        var isFalse = sqlServer ? "= 0" : "= FALSE";
        string[] statements =
        [
            $"""
            CREATE TABLE "Customers" (
                "CustomerID" {text}(5) NOT NULL PRIMARY KEY, "CompanyName" {text}(40) NOT NULL, "ContactName" {text}(30), "ContactTitle" {text}(30),
                "Address" {text}(60), "City" {text}(15), "Region" {text}(15), "PostalCode" {text}(10), "Country" {text}(15), "Phone" {text}(24), "Fax" {text}(24))
            """,
            $"""
            CREATE TABLE "Employees" (
                "EmployeeID" bigint NOT NULL PRIMARY KEY, "FirstName" {text}(10) NOT NULL, "Title" {text}(30), "City" {text}(15), "Country" {text}(15),
                "ReportsTo" bigint REFERENCES "Employees" ("EmployeeID"))
            """,
            $"""
            CREATE TABLE "Products" (
                "ProductID" int NOT NULL PRIMARY KEY, "ProductName" {text}(40) NOT NULL, "SupplierID" int, "CategoryID" int,
                "UnitPrice" decimal(18,2), "UnitsInStock" int NOT NULL, "Discontinued" {boolean} NOT NULL)
            """,
            $"""
            CREATE TABLE "Orders" (
                "OrderID" int NOT NULL PRIMARY KEY, "CustomerID" {text}(5) REFERENCES "Customers" ("CustomerID"), "EmployeeID" bigint, "OrderDate" {dateTime})
            """,
            """
            CREATE TABLE "Order Details" (
                "OrderID" int NOT NULL REFERENCES "Orders" ("OrderID"), "ProductID" int NOT NULL REFERENCES "Products" ("ProductID"),
                "UnitPrice" decimal(18,2) NOT NULL, "Quantity" smallint NOT NULL, "Discount" real NOT NULL, PRIMARY KEY ("OrderID", "ProductID"))
            """,
            """
            CREATE VIEW "CustomerQueries" AS SELECT "CompanyName", "ContactName", "ContactTitle", "Address", "City" FROM "Customers"
            """,
            """
            CREATE VIEW "OrderQueries" AS SELECT "CustomerID" FROM "Orders"
            """,
            $"""
            CREATE VIEW "ProductQueries" AS SELECT "ProductID", "ProductName", 'Food' AS "CategoryName" FROM "Products" WHERE "Discontinued" {isFalse}
            """,
            $"""
            CREATE VIEW "ProductViews" AS SELECT "ProductID", "ProductName",
                CASE "CategoryID" WHEN 1 THEN 'Beverages' WHEN 2 THEN 'Condiments' WHEN 3 THEN 'Confections' WHEN 4 THEN 'Dairy Products'
                    WHEN 5 THEN 'Grains/Cereals' WHEN 6 THEN 'Meat/Poultry' WHEN 7 THEN 'Produce' ELSE 'Seafood' END AS "CategoryName"
            FROM "Products" WHERE "Discontinued" {isFalse}
            """,
            """
            CREATE VIEW "CustomerQueriesWithQueryFilter" AS SELECT c."CompanyName", 'A' AS "SearchTerm",
                CAST((SELECT COUNT(*) FROM "Orders" o WHERE o."CustomerID" = c."CustomerID") AS int) AS "OrderCount"
            FROM "Customers" c
            """,
        ];
        foreach (var statement in statements)
        {
            await RunAsync(connection, statement);
        }

        var data = NorthwindData.Instance;
        await InsertAsync(connection, sqlServer, "Customers", "CustomerID,CompanyName,ContactName,ContactTitle,Address,City,Region,PostalCode,Country,Phone,Fax", data.Customers.Select(
            c => new object?[] { c.CustomerID, c.CompanyName, c.ContactName, c.ContactTitle, c.Address, c.City, c.Region, c.PostalCode, c.Country, c.Phone, c.Fax }));
        await InsertAsync(connection, sqlServer, "Employees", "EmployeeID,FirstName,Title,City,Country,ReportsTo", data.Employees.Select(
            e => new object?[] { e.EmployeeID, e.FirstName, e.Title, e.City, e.Country, e.ReportsTo }));
        await InsertAsync(connection, sqlServer, "Products", "ProductID,ProductName,SupplierID,CategoryID,UnitPrice,UnitsInStock,Discontinued", data.Products.Select(
            p => new object?[] { p.ProductID, p.ProductName, p.SupplierID, p.CategoryID, p.UnitPrice, p.UnitsInStock, p.Discontinued }));
        await InsertAsync(connection, sqlServer, "Orders", "OrderID,CustomerID,EmployeeID,OrderDate", data.Orders.Select(
            o => new object?[] { o.OrderID, o.CustomerID, o.EmployeeID, o.OrderDate }));
        await InsertAsync(connection, sqlServer, "Order Details", "OrderID,ProductID,UnitPrice,Quantity,Discount", data.OrderDetails.Select(
            d => new object?[] { d.OrderID, d.ProductID, d.UnitPrice, d.Quantity, d.Discount }));
    }

    private static async Task InsertAsync(DbConnection connection, bool sqlServer, string table, string columns, IEnumerable<object?[]> rows)
    {
        var columnList = string.Join(", ", columns.Split(',').Select(c => $"\"{c}\""));
        foreach (var batch in rows.Chunk(500))
        {
            var values = string.Join(",\n", batch.Select(row => $"({string.Join(", ", row.Select(v => Literal(v, sqlServer)))})"));
            await RunAsync(connection, $"INSERT INTO \"{table}\" ({columnList}) VALUES {values}");
        }
    }

    private static string Literal(object? value, bool sqlServer) => value switch
    {
        null => "NULL",
        string s => (sqlServer ? "N'" : "'") + s.Replace("'", "''") + "'",
        bool b => sqlServer ? (b ? "1" : "0") : (b ? "TRUE" : "FALSE"),
        DateTime d => $"'{d:yyyy-MM-ddTHH:mm:ss.fff}'",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => throw new NotSupportedException(value.GetType().Name),
    };

    private static async Task RunAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
