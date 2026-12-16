using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests;

/// <summary>
/// The first vertical slice end to end: Where/OrderBy/Skip/Take/First/Count, InsertAsync with read-back, connections,
/// transactions and logging. One abstract suite, run once per provider (ARCHITECTURE.md §9).
/// </summary>
public abstract class QuerySliceTests(IDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Requirement", "QRY-1")]
    [Trait("Requirement", "QRY-9")]
    public async Task Where_order_skip_take_with_captured_variables()
    {
        await using var db = fixture.CreateContext();
        var maxId = TestData.SeededProductCount;

        var products = await db.Products
            .Where(p => p.Id <= maxId && p.IsActive)
            .OrderByDescending(p => p.Price)
            .Skip(1)
            .Take(2)
            .ToListAsync(Ct);

        Assert.Equal(["Lamp", "Notebook"], products.Select(p => p.Name));
        Assert.Equal(30.00m, products[0].Price);
        Assert.Equal("SKU-003", products[0].Sku);
    }

    [Fact]
    [Trait("Requirement", "QRY-5")]
    public async Task FirstOrDefaultAsync_returns_the_entity_or_null()
    {
        await using var db = fixture.CreateContext();

        var mug = await db.Products.FirstOrDefaultAsync(p => p.Sku == "SKU-004", Ct);
        var missing = await db.Products.FirstOrDefaultAsync(p => p.Sku == "does-not-exist", Ct);

        Assert.NotNull(mug);
        Assert.Equal(("Mug", 40.00m, true, (string?)null), (mug.Name, mug.Price, mug.IsActive, mug.Category));
        Assert.Null(missing);
    }

    [Fact]
    [Trait("Requirement", "QRY-5")]
    [Trait("Requirement", "QRY-7")]
    public async Task CountAsync_with_csharp_null_semantics()
    {
        await using var db = fixture.CreateContext();
        string? noCategory = null;
        var office = "Office";

        Assert.Equal(4, await db.Products.CountAsync(p => p.Id <= TestData.SeededProductCount && p.IsActive, Ct));
        Assert.Equal(1, await db.Products.CountAsync(p => p.Id <= TestData.SeededProductCount && p.Category == noCategory, Ct));
        Assert.Equal(3, await db.Products.CountAsync(p => p.Id <= TestData.SeededProductCount && p.Category != office, Ct));
        Assert.Equal(5L, await db.Products.Where(p => p.Id <= TestData.SeededProductCount).LongCountAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-5")]
    public async Task Sync_and_streaming_enumeration()
    {
        await using var db = fixture.CreateContext();

        var sync = db.Products.Where(p => p.Id <= TestData.SeededProductCount).OrderBy(p => p.Id).ToList();
        var streamed = new List<string>();
        await foreach (var product in db.Products.Where(p => p.Id <= TestData.SeededProductCount).OrderBy(p => p.Id).AsAsyncEnumerable().WithCancellation(Ct))
        {
            streamed.Add(product.Sku);
        }

        Assert.Equal(["SKU-001", "SKU-002", "SKU-003", "SKU-004", "SKU-005"], sync.Select(p => p.Sku));
        Assert.Equal(sync.Select(p => p.Sku), streamed);
    }

    [Fact]
    [Trait("Requirement", "QRY-6")]
    public async Task FindAsync_by_single_and_composite_key()
    {
        await using var db = fixture.CreateContext();

        var pen = await db.Products.FindAsync([1], Ct);
        var tag = await db.ProductTags.FindAsync([1, "writing"], Ct);
#pragma warning disable xUnit1051 // The token is passed: FindAsync(key, token) binds to the params overload, as in EF Core.
        var none = await db.Products.FindAsync(-1, Ct);
#pragma warning restore xUnit1051

        Assert.Equal("Pen", pen?.Name);
        Assert.NotNull(tag);
        Assert.Null(none);
    }

    [Fact]
    [Trait("Requirement", "VAL-1")]
    [Trait("Requirement", "VAL-3")]
    [Trait("Requirement", "MAP-1")]
    public async Task Complex_types_converters_and_strongly_typed_ids_round_trip()
    {
        await using var db = fixture.CreateContext();

        var customers = await db.Customers.IgnoreQueryFilters()
            .Where(c => c.Address.City == "Oslo")
            .OrderBy(c => c.Name)
            .ToListAsync(Ct);
        var paid = await db.Orders.IgnoreQueryFilters().CountAsync(o => o.Id <= 5 && o.Status == OrderStatus.Paid, Ct);

        Assert.Equal(["Alice", "Carol"], customers.Select(c => c.Name));
        Assert.Equal(new CustomerId(1), customers[0].Id);
        Assert.Equal(new Address { Street = "1 Main St", City = "Oslo", PostCode = "0150" }, customers[0].Address);
        Assert.Equal(2, paid);
    }

    [Fact]
    [Trait("Requirement", "MAP-8")]
    public async Task Keyless_view_is_queryable()
    {
        await using var db = fixture.CreateContext();

        var alice = await db.CustomerOrderSummaries.FirstOrDefaultAsync(s => s.CustomerName == "Alice", Ct);

        Assert.NotNull(alice);
        Assert.Equal((new CustomerId(1), 2, 50.00m), (alice.CustomerId, alice.OrderCount, alice.TotalSpent));
    }

    [Fact]
    [Trait("Requirement", "WRT-1")]
    public async Task InsertAsync_reads_back_identity()
    {
        await using var db = fixture.CreateContext();
        var product = new Product { Sku = TestData.Unique("INS"), Name = "Inserted", Price = 12.34m, IsActive = true, Version = 1 };

        await db.Products.InsertAsync(product, Ct);

        Assert.True(product.Id > TestData.SeededProductCount);
        var loaded = await db.Products.FirstOrDefaultAsync(p => p.Id == product.Id, Ct);
        Assert.NotNull(loaded);
        Assert.Equal((product.Sku, 12.34m, 1), (loaded.Sku, loaded.Price, loaded.Version));
    }

    [Fact]
    [Trait("Requirement", "WRT-1")]
    [Trait("Requirement", "CON-1")]
    public async Task InsertAsync_reads_back_identity_through_converter_and_row_version()
    {
        await using var db = fixture.CreateContext();
        var customer = new Customer { Name = TestData.Unique("Cust"), Address = new Address { Street = "9 Test St", City = "Trondheim" }, TenantId = TestData.DefaultTenant };
        await db.Customers.InsertAsync(customer, Ct);
        var order = new Order { CustomerId = customer.Id, Status = OrderStatus.Pending, Total = 5m, TenantId = TestData.DefaultTenant, CreatedAt = DateTime.UtcNow };

        await db.Orders.InsertAsync(order, Ct);

        Assert.True(customer.Id.Value > 3);
        Assert.True(order.Id > 5);
        if (fixture.Provider == ProviderKind.SqlServer)
        {
            Assert.Equal(8, order.RowVersion?.Length);
        }
        else
        {
            Assert.NotEqual(0u, order.Xmin);
        }

        var stored = await db.Orders.IgnoreQueryFilters().FirstOrDefaultAsync(o => o.Id == order.Id, Ct);
        Assert.Equal(OrderStatus.Pending, stored?.Status);
        Assert.Equal(customer.Id, stored?.CustomerId);
    }

    [Fact]
    [Trait("Requirement", "WRT-1")]
    [Trait("Requirement", "MAP-10")]
    public async Task InsertAsync_generates_version_7_guid_keys_on_the_client()
    {
        await using var db = fixture.CreateContext();
        var payment = new Payment { OrderId = 1, Amount = 1.5m, PaidAt = DateTime.UtcNow };

        await db.Payments.InsertAsync(payment, Ct);

        Assert.NotEqual(Guid.Empty, payment.Id);
        Assert.Equal(7, payment.Id.Version);
        Assert.Equal(1.5m, (await db.Payments.FirstOrDefaultAsync(p => p.Id == payment.Id, Ct))?.Amount);
    }

    [Fact]
    [Trait("Requirement", "WRT-1")]
    [Trait("Requirement", "MAP-1")]
    public async Task InsertAsync_with_composite_key()
    {
        await using var db = fixture.CreateContext();
        var tag = TestData.Unique("tag");

        await db.ProductTags.InsertAsync(new ProductTag { ProductId = 2, Tag = tag }, Ct);

        Assert.Equal(1, await db.ProductTags.CountAsync(t => t.ProductId == 2 && t.Tag == tag, Ct));
    }

    [Fact]
    [Trait("Requirement", "CTX-4")]
    public async Task Concurrent_operations_on_one_context_use_separate_connections()
    {
        await using var db = fixture.CreateContext();

        var counts = await Task.WhenAll(Enumerable.Range(1, 5).Select(i => db.Products.CountAsync(p => p.Id == i, Ct)));

        Assert.All(counts, c => Assert.Equal(1, c));
    }

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Transaction_rollback_discards_inserts()
    {
        await using var db = fixture.CreateContext();
        var sku = TestData.Unique("TX");

        await using (var transaction = await db.BeginTransactionAsync(cancellationToken: Ct))
        {
            Assert.Same(transaction, db.CurrentTransaction);
            await db.Products.InsertAsync(new Product { Sku = sku, Name = "Rolled back", Price = 1m }, Ct);
            Assert.Equal(1, await db.Products.CountAsync(p => p.Sku == sku, Ct));
            await transaction.RollbackAsync(Ct);
        }

        Assert.Null(db.CurrentTransaction);
        Assert.Equal(0, await db.Products.CountAsync(p => p.Sku == sku, Ct));
    }

    [Fact]
    [Trait("Requirement", "TX-2")]
    public async Task Transaction_commit_keeps_inserts()
    {
        await using var db = fixture.CreateContext();
        var sku = TestData.Unique("TXC");

        await using (var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Ct))
        {
            await db.Products.InsertAsync(new Product { Sku = sku, Name = "Committed", Price = 1m }, Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(1, await db.Products.CountAsync(p => p.Sku == sku, Ct));
    }

    [Fact]
    [Trait("Requirement", "TX-3")]
    public async Task Overlapping_operations_in_a_transaction_throw()
    {
        await using var db = fixture.CreateContext();
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);

        await using var enumerator = db.Products.AsAsyncEnumerable().GetAsyncEnumerator(Ct);
        Assert.True(await enumerator.MoveNextAsync());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Products.CountAsync(Ct));
        Assert.Contains("while a transaction is active", error.Message);
    }

    [Fact]
    [Trait("Requirement", "TX-4")]
    public async Task UseTransaction_shares_an_external_connection_and_transaction()
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var db = fixture.CreateContext();
        db.UseTransaction(transaction);
        var sku = TestData.Unique("EXT");

        await db.Products.InsertAsync(new Product { Sku = sku, Name = "External", Price = 2m }, Ct);

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = fixture.Provider == ProviderKind.SqlServer
                ? $"SELECT COUNT(*) FROM [Products] WHERE [Sku] = '{sku}'"
                : $"SELECT COUNT(*) FROM \"Products\" WHERE \"Sku\" = '{sku}'";
            Assert.Equal(1L, Convert.ToInt64(await command.ExecuteScalarAsync(Ct)));
        }

        await transaction.RollbackAsync(Ct);
        db.UseTransaction(null);
        Assert.Equal(0, await db.Products.CountAsync(p => p.Sku == sku, Ct));
    }

    [Fact]
    [Trait("Requirement", "DIA-1")]
    public async Task Executed_sql_is_logged_without_values_unless_sensitive_logging_is_on()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = fixture.CreateContext(configure: o => o.UseLoggerFactory(loggerFactory));
        var sku = "SKU-001";

        await db.Products.CountAsync(p => p.Sku == sku, Ct);

        var message = Assert.Single(logs.Messages, m => m.Category == "Rarugitu.EfMicro.Database.Command").Message;
        Assert.Contains("Executed DbCommand", message);
        Assert.Contains("1 rows", message);
        Assert.Contains("'?'", message);
        Assert.DoesNotContain("SKU-001", message);
        Assert.Contains("COUNT(", message);
    }

    [Fact]
    [Trait("Requirement", "FLT-1")]
    [Trait("Requirement", "FLT-2")]
    [Trait("Requirement", "FLT-3")]
    public async Task Query_filters_apply_per_context_and_can_be_ignored()
    {
        await using var db = fixture.CreateContext();
        await using var other = fixture.CreateContext(TestData.OtherTenant);

        var visible = await db.Orders.Where(o => o.Id <= 5).OrderBy(o => o.Id).Select(o => o.Id).ToListAsync(Ct);
        var otherVisible = await other.Orders.Where(o => o.Id <= 5).Select(o => o.Id).ToListAsync(Ct);
        var withDeleted = await db.Orders.IgnoreQueryFilters(["SoftDelete"]).Where(o => o.Id <= 5).CountAsync(Ct);
        var all = await db.Orders.IgnoreQueryFilters().Where(o => o.Id <= 5).CountAsync(Ct);

        Assert.Equal([1, 2, 4], visible);
        Assert.Equal([5], otherVisible);
        Assert.Equal(4, withDeleted);
        Assert.Equal(5, all);
    }
}

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlQuerySliceTests(PostgreSqlFixture fixture) : QuerySliceTests(fixture);

[Collection(SqlServerCollection.Name)]
public sealed class SqlServerQuerySliceTests(SqlServerFixture fixture) : QuerySliceTests(fixture);
