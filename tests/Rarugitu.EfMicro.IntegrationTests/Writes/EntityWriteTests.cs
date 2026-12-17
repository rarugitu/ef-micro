using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Writes;

/// <summary>
/// Entity writes end to end (WRT-*, CON-*, FLT-5, FLT-6, VAL-*): one abstract suite, run once per provider. Data is
/// isolated by unique values; checks use raw SQL or IgnoreQueryFilters so they don't depend on unrelated query features.
/// </summary>
public abstract class EntityWriteTests(IDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private bool IsSqlServer => fixture.Provider == ProviderKind.SqlServer;

    private string Q(string identifier) => fixture.Q(identifier);

    private static Product NewProduct(string sku, decimal price = 1m, int version = 0)
        => new() { Sku = sku, Name = "Name " + sku, Price = price, IsActive = true, Version = version };

    // ------------------------------------------------------------------ insert (WRT-1)

    [Fact]
    [Trait("Requirement", "WRT-1")]
    [Trait("Requirement", "VAL-1")]
    [Trait("Requirement", "VAL-3")]
    [Trait("Requirement", "MAP-6")]
    public async Task InsertAsync_round_trips_converters_complex_types_dates_and_non_public_setters()
    {
        await using var db = await WriteSchema.CreateContextAsync(fixture);
        var at = new DateTime(2026, 12, 16, 10, 20, 30, DateTimeKind.Utc).AddTicks(1230);
        var widget = new Widget
        {
            Name = "Zażółć gęślą jaźń — 你好 🎉",
            Kind = WidgetKind.Gizmo,
            Price = 12345678901234.5678m,
            Size = new Dimensions { Width = 1.25m, Height = 99999999.99m, Origin = new Point { X = -3, Y = 7 } },
            Notes = new string('x', 100_000) + "end",
            CreatedOn = new DateOnly(2024, 2, 29),
            At = at,
            Duration = new TimeSpan(0, 13, 14, 15, 160),
            Code = TestData.Unique("W"),
            Version = 5,
        };
        widget.SetSecret("s3cr3t");
        var before = DateTime.UtcNow.AddMinutes(-5);

        await db.Widgets.InsertAsync(widget, Ct);

        Assert.True(widget.Id > 0);
        Assert.InRange(widget.NameLength, 20, widget.Name.Length); // the database counts the emoji as 1 or 2 characters
        Assert.InRange(widget.CreatedAt, before, DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(5, widget.Version); // inserted as given (CON-2)

        var loaded = await db.Widgets.FirstOrDefaultAsync(w => w.Id == widget.Id, Ct);
        Assert.NotNull(loaded);
        Assert.Equal(widget.Name, loaded.Name);
        Assert.Equal(WidgetKind.Gizmo, loaded.Kind);
        Assert.Equal(12345678901234.5678m, loaded.Price);
        Assert.Equal((1.25m, 99999999.99m, -3, 7), (loaded.Size!.Width, loaded.Size.Height, loaded.Size.Origin.X, loaded.Size.Origin.Y));
        Assert.Equal(widget.Notes, loaded.Notes);
        Assert.Equal(widget.CreatedOn, loaded.CreatedOn);
        Assert.Equal(IsSqlServer ? at : at.AddTicks(-(at.Ticks % 10)), DateTime.SpecifyKind(loaded.At, DateTimeKind.Utc)); // PostgreSQL stores microseconds
        Assert.Equal(widget.Duration, loaded.Duration);
        Assert.Equal(widget.Code, loaded.Code);
        Assert.Equal("s3cr3t", loaded.Secret);
        Assert.Equal(widget.NameLength, loaded.NameLength);
        Assert.Equal(1, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Widgets")} WHERE {Q("Id")} = {widget.Id} AND {Q("Kind")} = 'Gizmo'", Ct));
    }

    [Fact]
    [Trait("Requirement", "VAL-2")]
    public async Task InsertAsync_stores_a_null_optional_complex_type_as_null_columns()
    {
        await using var db = await WriteSchema.CreateContextAsync(fixture);
        var widget = new Widget { Name = "No size", Code = TestData.Unique("N"), At = DateTime.UtcNow, Size = null };

        await db.Widgets.InsertAsync(widget, Ct);

        Assert.Equal(1, await fixture.CountAsync(
            $"SELECT COUNT(*) FROM {Q("Widgets")} WHERE {Q("Id")} = {widget.Id} AND {Q("Size_Width")} IS NULL AND {Q("Size_Height")} IS NULL AND {Q("Size_Origin_X")} IS NULL AND {Q("Size_Origin_Y")} IS NULL",
            Ct));
    }

    [Fact]
    [Trait("Requirement", "WRT-6")]
    public async Task Writes_are_shallow_navigations_are_ignored_and_foreign_keys_written_as_is()
    {
        await using var db = fixture.CreateContext();
        var customersBefore = await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Customers")}", Ct);
        var order = new Order
        {
            CustomerId = new CustomerId(2),
            Customer = new Customer { Name = "Never inserted", TenantId = TestData.DefaultTenant },
            Status = OrderStatus.Pending,
            Total = 3m,
            TenantId = TestData.DefaultTenant,
            CreatedAt = DateTime.UtcNow,
            Lines = [new OrderLine { ProductId = 1, Quantity = 1, UnitPrice = 1m }],
        };

        await db.Orders.InsertAsync(order, Ct);

        Assert.Equal(customersBefore, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Customers")}", Ct));
        Assert.Equal(0, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("OrderLines")} WHERE {Q("OrderId")} = {order.Id}", Ct));
        Assert.Equal(1, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Orders")} WHERE {Q("Id")} = {order.Id} AND {Q("CustomerId")} = 2", Ct));
    }

    [Fact]
    [Trait("Requirement", "FLT-6")]
    public async Task Inserts_are_never_constrained_by_query_filters()
    {
        await using var db = fixture.CreateContext(TestData.DefaultTenant);
        var customer = new Customer { Name = TestData.Unique("Other"), TenantId = TestData.OtherTenant, Address = new Address { Street = "s", City = "c" } };

        await db.Customers.InsertAsync(customer, Ct);

        Assert.Equal(1, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Customers")} WHERE {Q("Id")} = {customer.Id.Value}", Ct));
    }

    [Fact]
    [Trait("Requirement", "WRT-1")]
    public async Task InsertAsync_wraps_provider_errors_and_keeps_the_inner_exception()
    {
        await using var db = fixture.CreateContext();

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.Products.InsertAsync(NewProduct("SKU-001"), Ct));

        Assert.IsAssignableFrom<System.Data.Common.DbException>(error.InnerException);
        Assert.Equal(typeof(Product), error.EntityType);
        Assert.Contains("'Product'", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Requirement", "DIA-1")]
    public async Task Provider_error_text_is_copied_into_the_message_only_with_sensitive_data_logging(bool sensitive)
    {
        // Provider messages can contain data (SQL Server: "The duplicate key value is (...)").
        await using var db = fixture.CreateContext(configure: o => o.EnableSensitiveDataLogging(sensitive));

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.Products.InsertAsync(NewProduct("SKU-001"), Ct));

        var providerMessage = Assert.IsAssignableFrom<System.Data.Common.DbException>(error.InnerException).Message;
        if (sensitive)
        {
            Assert.Contains(providerMessage, error.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain(providerMessage, error.Message, StringComparison.Ordinal);
            Assert.Contains("See the inner exception", error.Message, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------ insert range (WRT-2)

    [Fact]
    [Trait("Requirement", "WRT-2")]
    public async Task InsertRangeAsync_writes_generated_values_back_to_the_right_instances_across_batches()
    {
        await using var db = fixture.CreateContext();
        var prefix = TestData.Unique("R") + "-";
        var products = Enumerable.Range(0, 5_000).Select(i => NewProduct(prefix + i.ToString("D5"), i)).ToList();

        await db.Products.InsertRangeAsync(products, Ct);

        var stored = await fixture.ReadMapAsync($"SELECT {Q("Sku")}, {Q("Id")} FROM {Q("Products")} WHERE {Q("Sku")} LIKE '{prefix}%'", Ct);
        Assert.Equal(5_000, stored.Count);
        Assert.All(products, p => Assert.Equal(stored[p.Sku], p.Id));
        Assert.Equal(5_000, products.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    [Trait("Requirement", "WRT-2")]
    public async Task InsertRangeAsync_with_a_large_batch_size_uses_the_parameter_limit()
    {
        await using var db = fixture.CreateContext(configure: o => WithMaxBatchSize(o, 100_000));
        var prefix = TestData.Unique("L") + "-";
        var products = Enumerable.Range(0, 3_000).Select(i => NewProduct(prefix + i.ToString("D4"))).ToList();

        await db.Products.InsertRangeAsync(products, Ct);

        var stored = await fixture.ReadMapAsync($"SELECT {Q("Sku")}, {Q("Id")} FROM {Q("Products")} WHERE {Q("Sku")} LIKE '{prefix}%'", Ct);
        Assert.All(products, p => Assert.Equal(stored[p.Sku], p.Id));
    }

    [Fact]
    [Trait("Requirement", "WRT-2")]
    [Trait("Requirement", "TX-1")]
    public async Task InsertRangeAsync_failing_midway_leaves_no_rows_and_no_generated_values()
    {
        await using var db = fixture.CreateContext();
        var prefix = TestData.Unique("F") + "-";
        var products = Enumerable.Range(0, 100).Select(i => NewProduct(prefix + i.ToString("D3"))).ToList();
        products[80] = NewProduct("SKU-001"); // unique constraint violation in the second batch

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.Products.InsertRangeAsync(products, Ct));

        Assert.IsAssignableFrom<System.Data.Common.DbException>(error.InnerException);
        Assert.Equal(0, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Products")} WHERE {Q("Sku")} LIKE '{prefix}%'", Ct));
        Assert.All(products, p => Assert.Equal(0, p.Id));
    }

    [Fact]
    [Trait("Requirement", "WRT-2")]
    [Trait("Requirement", "MAP-10")]
    [Trait("Requirement", "MAP-7")]
    public async Task InsertRangeAsync_with_client_generated_and_composite_keys()
    {
        await using var db = fixture.CreateContext();
        var payments = Enumerable.Range(1, 60).Select(i => new Payment { OrderId = 1, Amount = i, PaidAt = DateTime.UtcNow }).ToList();
        var tag = TestData.Unique("t");
        var tags = Enumerable.Range(1, 5).Select(i => new ProductTag { ProductId = i, Tag = tag }).ToList();

        await db.Payments.InsertRangeAsync(payments, Ct);
        await db.ProductTags.InsertRangeAsync(tags, Ct);

        Assert.All(payments, p => GeneratedGuids.AssertGenerated(IsSqlServer, p.Id));
        Assert.Equal(60, payments.Select(p => p.Id).Distinct().Count());
        var ids = string.Join(", ", payments.Select(p => $"'{p.Id}'"));
        Assert.Equal(60, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Payments")} WHERE {Q("Id")} IN ({ids})", Ct));
        Assert.Equal(5, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("ProductTags")} WHERE {Q("Tag")} = '{tag}'", Ct));
    }

    // ------------------------------------------------------------------ update (WRT-3, WRT-9)

    [Fact]
    [Trait("Requirement", "WRT-3")]
    public async Task UpdateAsync_writes_all_columns_and_reads_back_computed_values()
    {
        await using var db = await WriteSchema.CreateContextAsync(fixture);
        var widget = new Widget { Name = "abc", Code = TestData.Unique("U"), At = DateTime.UtcNow, Size = new Dimensions { Width = 1 } };
        await db.Widgets.InsertAsync(widget, Ct);
        var createdAt = widget.CreatedAt;

        widget.Name = "abcdefgh";
        widget.Kind = WidgetKind.Doohickey;
        widget.Size = null;
        widget.SetSecret(null);
        await db.Widgets.UpdateAsync(widget, Ct);

        Assert.Equal(8, widget.NameLength);
        Assert.Equal(1, widget.Version);
        var loaded = await db.Widgets.FirstOrDefaultAsync(w => w.Id == widget.Id, Ct);
        Assert.Equal(("abcdefgh", WidgetKind.Doohickey, (string?)null, 1, createdAt), (loaded!.Name, loaded.Kind, loaded.Secret, loaded.Version, loaded.CreatedAt));
        Assert.Equal(1, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Widgets")} WHERE {Q("Id")} = {widget.Id} AND {Q("Size_Width")} IS NULL", Ct));
    }

    [Fact]
    [Trait("Requirement", "WRT-3")]
    [Trait("Requirement", "VAL-5")]
    public async Task UpdateAsync_with_strongly_typed_key()
    {
        await using var db = fixture.CreateContext();
        var customer = new Customer { Name = TestData.Unique("C"), TenantId = TestData.DefaultTenant, Address = new Address { Street = "1", City = "Oslo" } };
        await db.Customers.InsertAsync(customer, Ct);

        customer.Email = "new@example.com";
        customer.Address = customer.Address with { City = "Kraków" };
        await db.Customers.UpdateAsync(customer, Ct);

        Assert.Equal(1, await fixture.CountAsync(
            $"SELECT COUNT(*) FROM {Q("Customers")} WHERE {Q("Id")} = {customer.Id.Value} AND {Q("Email")} = 'new@example.com' AND {Q("Address_City")} = {(IsSqlServer ? "N" : "")}'Kraków'",
            Ct));
    }

    [Fact]
    [Trait("Requirement", "WRT-9")]
    public async Task Partial_update_writes_only_the_selected_columns()
    {
        await using var db = fixture.CreateContext();
        var product = NewProduct(TestData.Unique("P"), 10m);
        await db.Products.InsertAsync(product, Ct);
        await fixture.ExecuteAsync($"UPDATE {Q("Products")} SET {Q("Category")} = 'Changed elsewhere' WHERE {Q("Id")} = {product.Id}", Ct);

        product.Price = 20m;
        product.Name = "Renamed";
        product.Category = "Ignored";
        await db.Products.UpdateAsync(product, p => new { p.Price, p.Name }, Ct);
        product.IsActive = false;
        await db.Products.UpdateAsync(product, p => p.IsActive, Ct);

        Assert.Equal(2, product.Version);
        Assert.Equal(1, await fixture.CountAsync(
            $"SELECT COUNT(*) FROM {Q("Products")} WHERE {Q("Id")} = {product.Id} AND {Q("Price")} = 20 AND {Q("Name")} = 'Renamed' AND {Q("Category")} = 'Changed elsewhere' AND {Q("Version")} = 2",
            Ct));
    }

    [Fact]
    [Trait("Requirement", "WRT-3")]
    [Trait("Requirement", "CON-3")]
    public async Task UpdateAsync_of_a_missing_row_throws_with_entity_type_and_key()
    {
        await using var db = fixture.CreateContext();
        var missing = NewProduct("missing");
        missing.Id = -42;

        var error = await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.Products.UpdateAsync(missing, Ct));

        Assert.Equal(typeof(Product), error.EntityType);
        Assert.Equal(new object?[] { -42 }, error.KeyValues);
        Assert.Contains("'Product'", error.Message);
        Assert.DoesNotContain("-42", error.Message); // key values only with sensitive data logging (W-12)
        Assert.Equal(0, missing.Version);
    }

    // ------------------------------------------------------------------ delete (WRT-4)

    [Fact]
    [Trait("Requirement", "WRT-4")]
    [Trait("Requirement", "MAP-7")]
    public async Task DeleteAsync_twice_throws_the_second_time()
    {
        await using var db = fixture.CreateContext();
        var tag = new ProductTag { ProductId = 3, Tag = TestData.Unique("d") };
        await db.ProductTags.InsertAsync(tag, Ct);

        await db.ProductTags.DeleteAsync(tag, Ct);
        var error = await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.ProductTags.DeleteAsync(tag, Ct));

        Assert.Equal(new object?[] { 3, tag.Tag }, error.KeyValues);
        Assert.DoesNotContain(tag.Tag, error.Message); // key values only with sensitive data logging (W-12)
        Assert.Equal(0, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("ProductTags")} WHERE {Q("Tag")} = '{tag.Tag}'", Ct));
    }

    // ------------------------------------------------------------------ concurrency (CON-1, CON-2)

    [Fact]
    [Trait("Requirement", "CON-2")]
    public async Task Version_counter_conflict_between_two_contexts()
    {
        await using var first = fixture.CreateContext();
        await using var second = fixture.CreateContext();
        var product = NewProduct(TestData.Unique("V"));
        await first.Products.InsertAsync(product, Ct);
        var copy = await second.Products.FirstOrDefaultAsync(p => p.Id == product.Id, Ct);

        product.Price = 2m;
        await first.Products.UpdateAsync(product, Ct);
        copy!.Price = 3m;
        var error = await Assert.ThrowsAsync<MicroConcurrencyException>(() => second.Products.UpdateAsync(copy, Ct));
        var deleteError = await Assert.ThrowsAsync<MicroConcurrencyException>(() => second.Products.DeleteAsync(copy, Ct));

        Assert.Contains("'Version'", error.Message);
        Assert.Equal(1, product.Version);
        Assert.Equal(0, copy.Version);
        Assert.IsType<MicroConcurrencyException>(deleteError);
        Assert.Equal(1, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Products")} WHERE {Q("Id")} = {product.Id} AND {Q("Price")} = 2 AND {Q("Version")} = 1", Ct));

        await first.Products.DeleteAsync(product, Ct);
        Assert.Equal(0, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Products")} WHERE {Q("Id")} = {product.Id}", Ct));
    }

    [Fact]
    [Trait("Requirement", "CON-1")]
    public async Task Row_version_conflict_between_two_contexts()
    {
        await using var first = fixture.CreateContext();
        await using var second = fixture.CreateContext();
        var order = new Order { CustomerId = new CustomerId(1), Status = OrderStatus.Pending, Total = 1m, TenantId = TestData.DefaultTenant, CreatedAt = DateTime.UtcNow };
        await first.Orders.InsertAsync(order, Ct);
        var copy = await second.Orders.IgnoreQueryFilters().FirstOrDefaultAsync(o => o.Id == order.Id, Ct);
        var tokenBefore = Token(order);
        Assert.Equal(tokenBefore, Token(copy!));

        order.Status = OrderStatus.Paid;
        await first.Orders.UpdateAsync(order, Ct);
        Assert.NotEqual(tokenBefore, Token(order)); // the new token is read back

        copy!.Total = 99m;
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => second.Orders.UpdateAsync(copy, Ct));
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => second.Orders.DeleteAsync(copy, Ct));

        order.Total = 5m;
        await first.Orders.UpdateAsync(order, Ct); // the read-back token is current
        await first.Orders.DeleteAsync(order, Ct);
        Assert.Equal(0, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Orders")} WHERE {Q("Id")} = {order.Id}", Ct));
    }

    [Fact]
    [Trait("Requirement", "FLT-5")]
    public async Task Soft_delete_filter_without_applyToWrites_does_not_block_updates()
    {
        await using var db = fixture.CreateContext();
        var order = new Order { CustomerId = new CustomerId(1), Status = OrderStatus.Cancelled, Total = 1m, IsDeleted = true, TenantId = TestData.DefaultTenant, CreatedAt = DateTime.UtcNow };
        await db.Orders.InsertAsync(order, Ct);

        order.Total = 2m;
        await db.Orders.UpdateAsync(order, Ct);
        await db.Orders.DeleteAsync(order, Ct);

        Assert.Equal(0, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Orders")} WHERE {Q("Id")} = {order.Id}", Ct));
    }

    // ------------------------------------------------------------------ write filters (FLT-5)

    [Fact]
    [Trait("Requirement", "FLT-5")]
    [Trait("Requirement", "FLT-3")]
    public async Task Tenant_filter_blocks_cross_tenant_update_and_delete_like_a_missing_row()
    {
        await using var other = fixture.CreateContext(TestData.OtherTenant);
        await using var mine = fixture.CreateContext(TestData.DefaultTenant);
        var foreign = new Customer { Name = TestData.Unique("Foreign"), TenantId = TestData.OtherTenant, Address = new Address { Street = "x", City = "y" } };
        await other.Customers.InsertAsync(foreign, Ct);

        foreign.Name = "Hijacked";
        var updateError = await Assert.ThrowsAsync<MicroConcurrencyException>(() => mine.Customers.UpdateAsync(foreign, Ct));
        var deleteError = await Assert.ThrowsAsync<MicroConcurrencyException>(() => mine.Customers.DeleteAsync(foreign, Ct));

        var missing = new Customer { Id = new CustomerId(-7), Name = "Missing", TenantId = TestData.DefaultTenant };
        var missingError = await Assert.ThrowsAsync<MicroConcurrencyException>(() => mine.Customers.UpdateAsync(missing, Ct));
        Assert.Equal(missingError.Message.Replace(missing.Id.ToString(), "KEY"), updateError.Message.Replace(foreign.Id.ToString(), "KEY"));
        Assert.IsType<MicroConcurrencyException>(deleteError);
        Assert.Equal(1, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Customers")} WHERE {Q("Id")} = {foreign.Id.Value} AND {Q("Name")} <> 'Hijacked'", Ct));

        // The owning tenant can write; the tenant value comes from each executing context (FLT-3).
        foreign.Name = "Renamed by owner";
        await other.Customers.UpdateAsync(foreign, Ct);
        await other.Customers.DeleteAsync(foreign, Ct);
        Assert.Equal(0, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Customers")} WHERE {Q("Id")} = {foreign.Id.Value}", Ct));
    }

    // ------------------------------------------------------------------ triggers (WRT-7)

    [Fact]
    [Trait("Requirement", "WRT-7")]
    [Trait("Requirement", "CON-1")]
    public async Task Tables_with_triggers_read_back_values_and_count_rows_correctly()
    {
        await using var db = await WriteSchema.CreateContextAsync(fixture);
        var items = Enumerable.Range(0, 50).Select(i => new AuditedItem { Name = TestData.Unique("item") }).ToList();
        var note = new AuditedNote { Text = TestData.Unique("note") };

        await db.AuditedItems.InsertRangeAsync(items, Ct);
        await db.AuditedNotes.InsertAsync(note, Ct);
        var item = items[7];
        var tokenBefore = IsSqlServer ? Convert.ToHexString(item.RowVersion!) : item.Xmin.ToString();
        item.Name = "renamed";
        await db.AuditedItems.UpdateAsync(item, Ct);
        note.Text = "changed";
        await db.AuditedNotes.UpdateAsync(note, Ct);
        await db.AuditedNotes.DeleteAsync(note, Ct);
        await db.AuditedItems.DeleteAsync(item, Ct);

        Assert.All(items, i => Assert.True(i.Id > 0));
        Assert.Equal(50, items.Select(i => i.Id).Distinct().Count());
        Assert.NotEqual(tokenBefore, IsSqlServer ? Convert.ToHexString(item.RowVersion!) : item.Xmin.ToString());
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.AuditedNotes.UpdateAsync(note, Ct));
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.AuditedNotes.DeleteAsync(note, Ct));
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.AuditedItems.DeleteAsync(item, Ct));
        Assert.True(await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("AuditTrail")} WHERE {Q("ItemId")} = {note.Id} AND {Q("TableName")} = 'AuditedNotes'", Ct) >= 3);
    }

    // ------------------------------------------------------------------ cancellation

    [Fact]
    public async Task Writes_honor_a_canceled_token()
    {
        await using var db = fixture.CreateContext();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        var sku = TestData.Unique("X");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.Products.InsertAsync(NewProduct(sku), canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.Products.InsertRangeAsync([NewProduct(sku + "a"), NewProduct(sku + "b")], canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.Products.UpdateAsync(new Product { Id = 1, Sku = "SKU-001", Name = "Pen" }, canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.Products.DeleteAsync(new Product { Id = 1, Sku = "SKU-001", Name = "Pen" }, canceled.Token));

        Assert.Equal(0, await fixture.CountAsync($"SELECT COUNT(*) FROM {Q("Products")} WHERE {Q("Sku")} LIKE '{sku}%'", Ct));
    }

    private string Token(Order order) => IsSqlServer ? Convert.ToHexString(order.RowVersion ?? []) : order.Xmin.ToString();

    private void WithMaxBatchSize(MicroContextOptionsBuilder options, int size)
    {
        var current = options.Options.Provider!;
        if (IsSqlServer)
        {
            var connection = fixture.CreateConnection();
            options.UseSqlServer(connection.ConnectionString, o => o.MaxBatchSize(size));
            connection.Dispose();
        }
        else
        {
            options.UseNpgsql((Npgsql.NpgsqlDataSource)current.DataSource!, o => o.MaxBatchSize(size));
        }
    }
}

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlEntityWriteTests(PostgreSqlFixture fixture) : EntityWriteTests(fixture);

[Collection(SqlServerCollection.Name)]
public sealed class SqlServerEntityWriteTests(SqlServerFixture fixture) : EntityWriteTests(fixture);
