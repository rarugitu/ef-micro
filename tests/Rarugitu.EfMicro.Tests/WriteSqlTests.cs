using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using Rarugitu.EfMicro.Update;

namespace Rarugitu.EfMicro.Tests;

// Entity shapes for write SQL tests (WRT-*, CON-*, FLT-5, WRT-7, VAL-1/2).
public class Ticket
{
    public int Id { get; set; }

    public string Title { get; set; } = "";

    public bool IsUrgent { get; set; }

    [DatabaseGenerated(DatabaseGeneratedOption.Computed)]
    public string? Summary { get; set; }

    /// <summary>SQL Server row version.</summary>
    public byte[]? RowVersion { get; set; }

    /// <summary>PostgreSQL row version (xmin).</summary>
    public uint Xmin { get; set; }
}

public class Gadget
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public Dimensions? Size { get; set; }

    [ConcurrencyCheck]
    public long Version { get; set; }
}

[ComplexType]
public class Dimensions
{
    public decimal Width { get; set; }

    public decimal Height { get; set; }

    public Point Origin { get; set; } = new();
}

[ComplexType]
public class Point
{
    public int X { get; set; }

    public int Y { get; set; }
}

public class TenantNote
{
    public int Id { get; set; }

    public Guid TenantId { get; set; }

    public bool IsArchived { get; set; }

    public bool IsDeleted { get; set; }

    public string Text { get; set; } = "";
}

public class AuditLog
{
    public int Id { get; set; }

    public string Message { get; set; } = "";
}

public class NavigationFiltered
{
    public int Id { get; set; }

    public int OwnerId { get; set; }

    public NoteOwner? Owner { get; set; }
}

public class NoteOwner
{
    public int Id { get; set; }

    public bool IsActive { get; set; }

    public List<NavigationFiltered> Items { get; set; } = [];
}

public sealed class NavigationFilterContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<NavigationFiltered> Items { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<NavigationFiltered>().HasQueryFilter("Owner", n => n.Owner!.IsActive, applyToWrites: true);
}

public sealed class WriteTestContext(MicroContextOptions options, bool sqlServer, Guid tenantId) : MicroContext(options)
{
    public MicroSet<Ticket> Tickets { get; set; } = null!;

    public MicroSet<Gadget> Gadgets { get; set; } = null!;

    public MicroSet<TenantNote> Notes { get; set; } = null!;

    public MicroSet<AuditLog> AuditLogs { get; set; } = null!;

    public Guid TenantId { get; } = tenantId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Ticket>(ticket =>
        {
            ticket.ToTable("Tickets", t => t.HasTrigger("trg_tickets"));
            if (sqlServer)
            {
                ticket.Property(t => t.RowVersion).IsRowVersion();
                ticket.Ignore(t => t.Xmin);
            }
            else
            {
                ticket.Property(t => t.Xmin).IsRowVersion();
                ticket.Ignore(t => t.RowVersion);
            }
        });

        modelBuilder.Entity<AuditLog>().ToTable("AuditLogs", t => t.HasTrigger("trg_audit"));

        modelBuilder.Entity<TenantNote>(note =>
        {
            note.HasQueryFilter("Tenant", n => n.TenantId == TenantId, applyToWrites: true);
            note.HasQueryFilter("Archive", n => !n.IsArchived, applyToWrites: true);
            note.HasQueryFilter("SoftDelete", n => !n.IsDeleted);
        });
    }

    public static WriteTestContext SqlServer(Guid? tenant = null) => new(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options, true, tenant ?? Guid.Empty);

    public static WriteTestContext Npgsql(Guid? tenant = null) => new(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options, false, tenant ?? Guid.Empty);
}

internal static class WriteSql
{
    private static UpdatePipeline Pipeline(MicroContext context) => (UpdatePipeline)context.Services.UpdatePipeline;

    public static string Insert<TEntity>(MicroContext context)
        => Pipeline(context).CreateInsertPlan(context.Model.GetEntityType(typeof(TEntity))).Sql.CommandText;

    public static string InsertBatch<TEntity>(MicroContext context, int rows)
    {
        var entityType = context.Model.GetEntityType(typeof(TEntity));
        var plan = Pipeline(context).CreateInsertPlan(entityType);
        var perRow = plan.Values.Count;
        var commands = Enumerable.Range(0, rows).Select(row => new Query.Sql.InsertCommand(
            plan.Table,
            plan.ValueColumns.Select((column, i) => new Query.Sql.ColumnValueSetter(column, new Query.Sql.SqlParameterExpression("p" + (row * perRow + i), plan.Values[i].ClrType, plan.Values[i].TypeMapping))).ToArray(),
            plan.ReturningColumns,
            plan.HasTriggers)).ToArray();
        return context.Options.Provider!.UpdateSqlGenerator.GenerateBatch(commands).CommandText;
    }

    public static string Update<TEntity>(MicroContext context)
        => Pipeline(context).GetUpdatePlan(context.Model.GetEntityType(typeof(TEntity)), context).Sql.CommandText;

    public static string Update<TEntity, TProperties>(MicroContext context, Expression<Func<TEntity, TProperties>> properties)
        => Pipeline(context).GetPartialUpdatePlan(context.Model.GetEntityType(typeof(TEntity)), properties, context).Sql.CommandText;

    public static string Delete<TEntity>(MicroContext context)
        => Pipeline(context).GetDeletePlan(context.Model.GetEntityType(typeof(TEntity)), context).Sql.CommandText;
}

/// <summary>Exact write SQL for SQL Server (the main safety net, as SQL Server can't run in the dev sandbox).</summary>
public class SqlServerWriteSqlTests
{
    private readonly ShopContext _shop = Contexts.SqlServer();
    private readonly WriteTestContext _db = WriteTestContext.SqlServer();

    [Fact]
    [Trait("Requirement", "WRT-1")]
    [Trait("Requirement", "VAL-2")]
    public void Insert_with_optional_nested_complex_type_and_version_counter()
        => Assert.Equal(
            """
            INSERT INTO [Gadgets] ([Name], [Size_Width], [Size_Height], [Size_Origin_X], [Size_Origin_Y], [Version])
            OUTPUT INSERTED.[Id]
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5);
            """,
            WriteSql.Insert<Gadget>(_db));

    [Fact]
    [Trait("Requirement", "WRT-2")]
    public void Insert_batch_is_one_statement_per_row_reading_back_in_order()
        => Assert.Equal(
            """
            INSERT INTO [Orders] ([CustomerId], [Status], [Total], [CreatedAt], [IsPriority], [ShippingDays])
            OUTPUT INSERTED.[Id]
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5);
            INSERT INTO [Orders] ([CustomerId], [Status], [Total], [CreatedAt], [IsPriority], [ShippingDays])
            OUTPUT INSERTED.[Id]
            VALUES (@p6, @p7, @p8, @p9, @p10, @p11);
            """,
            WriteSql.InsertBatch<Order>(_shop, 2));

    [Fact]
    [Trait("Requirement", "WRT-2")]
    public void Insert_batch_without_generated_values()
        => Assert.Equal(
            """
            INSERT INTO [ProductTags] ([ProductId], [Tag])
            VALUES (@p0, @p1);
            SELECT @@ROWCOUNT;
            INSERT INTO [ProductTags] ([ProductId], [Tag])
            VALUES (@p2, @p3);
            SELECT @@ROWCOUNT;
            """,
            WriteSql.InsertBatch<ProductTag>(_shop, 2));

    [Fact]
    [Trait("Requirement", "WRT-2")]
    [Trait("Requirement", "WRT-7")]
    public void Insert_batch_into_table_with_trigger_uses_one_table_variable_per_row()
        => Assert.Equal(
            """
            DECLARE @inserted0 TABLE ([Id] int, [Summary] nvarchar(max), [RowVersion] binary(8));
            INSERT INTO [Tickets] ([Title], [IsUrgent])
            OUTPUT INSERTED.[Id], INSERTED.[Summary], INSERTED.[RowVersion]
            INTO @inserted0
            VALUES (@p0, @p1);
            SELECT [t].[Id], [t].[Summary], [t].[RowVersion] FROM @inserted0 AS [t];
            DECLARE @inserted1 TABLE ([Id] int, [Summary] nvarchar(max), [RowVersion] binary(8));
            INSERT INTO [Tickets] ([Title], [IsUrgent])
            OUTPUT INSERTED.[Id], INSERTED.[Summary], INSERTED.[RowVersion]
            INTO @inserted1
            VALUES (@p2, @p3);
            SELECT [t].[Id], [t].[Summary], [t].[RowVersion] FROM @inserted1 AS [t];
            """,
            WriteSql.InsertBatch<Ticket>(_db, 2));

    [Fact]
    [Trait("Requirement", "WRT-3")]
    public void Update_writes_every_non_generated_column_by_key()
        => Assert.Equal(
            """
            UPDATE [Orders] SET [CustomerId] = @p0, [Status] = @p1, [Total] = @p2, [CreatedAt] = @p3, [IsPriority] = @p4, [ShippingDays] = @p5
            WHERE [Id] = @p6;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Update<Order>(_shop));

    [Fact]
    [Trait("Requirement", "WRT-3")]
    [Trait("Requirement", "MAP-2")]
    public void Update_uses_configured_column_names()
        => Assert.Equal(
            """
            UPDATE [Products] SET [product_name] = @p0, [Price] = @p1, [IsActive] = @p2, [Category] = @p3
            WHERE [ProductId] = @p4;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Update<Product>(_shop));

    [Fact]
    [Trait("Requirement", "CON-2")]
    [Trait("Requirement", "VAL-2")]
    public void Update_with_version_counter_checks_and_increments_it()
        => Assert.Equal(
            """
            UPDATE [Gadgets] SET [Name] = @p0, [Size_Width] = @p1, [Size_Height] = @p2, [Size_Origin_X] = @p3, [Size_Origin_Y] = @p4, [Version] = @p5 + 1
            WHERE [Id] = @p6 AND [Version] = @p5;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Update<Gadget>(_db));

    [Fact]
    [Trait("Requirement", "CON-1")]
    [Trait("Requirement", "WRT-7")]
    public void Update_with_row_version_on_table_with_trigger_reads_back_through_table_variable()
        => Assert.Equal(
            """
            DECLARE @updated0 TABLE ([Summary] nvarchar(max), [RowVersion] binary(8));
            UPDATE [Tickets] SET [Title] = @p0, [IsUrgent] = @p1
            OUTPUT INSERTED.[Summary], INSERTED.[RowVersion]
            INTO @updated0
            WHERE [Id] = @p2 AND [RowVersion] = @p3;
            SELECT [t].[Summary], [t].[RowVersion] FROM @updated0 AS [t];
            """,
            WriteSql.Update<Ticket>(_db));

    [Fact]
    [Trait("Requirement", "WRT-7")]
    public void Update_on_table_with_trigger_selects_its_own_row_count()
        => Assert.Equal(
            """
            UPDATE [AuditLogs] SET [Message] = @p0
            WHERE [Id] = @p1;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Update<AuditLog>(_db));

    [Fact]
    [Trait("Requirement", "WRT-4")]
    public void Delete_by_key()
        => Assert.Equal(
            """
            DELETE FROM [Orders]
            WHERE [Id] = @p0;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Delete<Order>(_shop));

    [Fact]
    [Trait("Requirement", "WRT-4")]
    [Trait("Requirement", "MAP-7")]
    public void Delete_by_composite_key()
        => Assert.Equal(
            """
            DELETE FROM [ProductTags]
            WHERE [ProductId] = @p0 AND [Tag] = @p1;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Delete<ProductTag>(_shop));

    [Fact]
    [Trait("Requirement", "CON-1")]
    [Trait("Requirement", "WRT-7")]
    public void Delete_with_row_version_on_table_with_trigger()
        => Assert.Equal(
            """
            DELETE FROM [Tickets]
            WHERE [Id] = @p0 AND [RowVersion] = @p1;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Delete<Ticket>(_db));

    [Fact]
    [Trait("Requirement", "CON-2")]
    public void Delete_with_version_counter()
        => Assert.Equal(
            """
            DELETE FROM [Gadgets]
            WHERE [Id] = @p0 AND [Version] = @p1;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Delete<Gadget>(_db));

    [Fact]
    [Trait("Requirement", "FLT-5")]
    public void Update_and_delete_apply_only_filters_marked_for_writes()
    {
        Assert.Equal(
            """
            UPDATE [Notes] SET [TenantId] = @p0, [IsArchived] = @p1, [IsDeleted] = @p2, [Text] = @p3
            WHERE [Id] = @p4 AND [Notes].[TenantId] = @__ef_filter_TenantId_0 AND [Notes].[IsArchived] = CAST(0 AS bit);
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Update<TenantNote>(_db));
        Assert.Equal(
            """
            DELETE FROM [Notes]
            WHERE [Id] = @p0 AND [Notes].[TenantId] = @__ef_filter_TenantId_0 AND [Notes].[IsArchived] = CAST(0 AS bit);
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Delete<TenantNote>(_db));
    }

    [Fact]
    [Trait("Requirement", "WRT-9")]
    public void Partial_update_writes_only_the_selected_columns()
    {
        Assert.Equal(
            """
            UPDATE [Orders] SET [Status] = @p0, [Total] = @p1
            WHERE [Id] = @p2;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Update<Order, object>(_shop, o => new { o.Total, o.Status }));
        Assert.Equal(
            """
            UPDATE [Orders] SET [Status] = @p0
            WHERE [Id] = @p1;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Update<Order, OrderStatus>(_shop, o => o.Status));
    }

    [Fact]
    [Trait("Requirement", "WRT-9")]
    [Trait("Requirement", "CON-2")]
    public void Partial_update_of_complex_members_still_checks_the_version_counter()
    {
        Assert.Equal(
            """
            UPDATE [Gadgets] SET [Size_Width] = @p0, [Size_Height] = @p1, [Size_Origin_X] = @p2, [Size_Origin_Y] = @p3, [Version] = @p4 + 1
            WHERE [Id] = @p5 AND [Version] = @p4;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Update<Gadget, Dimensions?>(_db, g => g.Size));
        Assert.Equal(
            """
            UPDATE [Gadgets] SET [Size_Origin_Y] = @p0, [Version] = @p1 + 1
            WHERE [Id] = @p2 AND [Version] = @p1;
            SELECT @@ROWCOUNT;
            """,
            WriteSql.Update<Gadget, int>(_db, g => g.Size!.Origin.Y));
    }
}

/// <summary>Exact write SQL for PostgreSQL.</summary>
public class PostgreSqlWriteSqlTests
{
    private readonly ShopContext _shop = Contexts.Npgsql();
    private readonly WriteTestContext _db = WriteTestContext.Npgsql();

    [Fact]
    [Trait("Requirement", "WRT-1")]
    [Trait("Requirement", "VAL-2")]
    public void Insert_with_optional_nested_complex_type()
        => Assert.Equal(
            """
            INSERT INTO "Gadgets" ("Name", "Size_Width", "Size_Height", "Size_Origin_X", "Size_Origin_Y", "Version")
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5)
            RETURNING "Id";
            """,
            WriteSql.Insert<Gadget>(_db));

    [Fact]
    [Trait("Requirement", "WRT-1")]
    [Trait("Requirement", "WRT-7")]
    public void Insert_into_table_with_trigger_still_uses_returning()
        => Assert.Equal(
            """
            INSERT INTO "Tickets" ("Title", "IsUrgent")
            VALUES (@p0, @p1)
            RETURNING "Id", "Summary", "xmin";
            """,
            WriteSql.Insert<Ticket>(_db));

    [Fact]
    [Trait("Requirement", "WRT-2")]
    public void Insert_batch_is_one_statement_per_row()
        => Assert.Equal(
            """
            INSERT INTO "Orders" ("CustomerId", "Status", "Total", "CreatedAt", "IsPriority", "ShippingDays")
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5)
            RETURNING "Id";
            INSERT INTO "Orders" ("CustomerId", "Status", "Total", "CreatedAt", "IsPriority", "ShippingDays")
            VALUES (@p6, @p7, @p8, @p9, @p10, @p11)
            RETURNING "Id";
            """,
            WriteSql.InsertBatch<Order>(_shop, 2));

    [Fact]
    [Trait("Requirement", "WRT-3")]
    public void Update_writes_every_non_generated_column_by_key()
        => Assert.Equal(
            """
            UPDATE "Orders" SET "CustomerId" = @p0, "Status" = @p1, "Total" = @p2, "CreatedAt" = @p3, "IsPriority" = @p4, "ShippingDays" = @p5
            WHERE "Id" = @p6;
            """,
            WriteSql.Update<Order>(_shop));

    [Fact]
    [Trait("Requirement", "CON-1")]
    public void Update_with_xmin_checks_it_and_reads_the_new_value_back()
        => Assert.Equal(
            """
            UPDATE "Tickets" SET "Title" = @p0, "IsUrgent" = @p1
            WHERE "Id" = @p2 AND "xmin" = @p3
            RETURNING "Summary", "xmin";
            """,
            WriteSql.Update<Ticket>(_db));

    [Fact]
    [Trait("Requirement", "CON-2")]
    public void Update_with_version_counter_checks_and_increments_it()
        => Assert.Equal(
            """
            UPDATE "Gadgets" SET "Name" = @p0, "Size_Width" = @p1, "Size_Height" = @p2, "Size_Origin_X" = @p3, "Size_Origin_Y" = @p4, "Version" = @p5 + 1
            WHERE "Id" = @p6 AND "Version" = @p5;
            """,
            WriteSql.Update<Gadget>(_db));

    [Fact]
    [Trait("Requirement", "CON-1")]
    public void Delete_with_xmin()
        => Assert.Equal(
            """
            DELETE FROM "Tickets"
            WHERE "Id" = @p0 AND "xmin" = @p1;
            """,
            WriteSql.Delete<Ticket>(_db));

    [Fact]
    [Trait("Requirement", "WRT-4")]
    [Trait("Requirement", "MAP-7")]
    public void Delete_by_composite_key()
        => Assert.Equal(
            """
            DELETE FROM "ProductTags"
            WHERE "ProductId" = @p0 AND "Tag" = @p1;
            """,
            WriteSql.Delete<ProductTag>(_shop));

    [Fact]
    [Trait("Requirement", "FLT-5")]
    public void Update_and_delete_apply_only_filters_marked_for_writes()
    {
        Assert.Equal(
            """
            UPDATE "Notes" SET "TenantId" = @p0, "IsArchived" = @p1, "IsDeleted" = @p2, "Text" = @p3
            WHERE "Id" = @p4 AND "Notes"."TenantId" = @__ef_filter_TenantId_0 AND NOT ("Notes"."IsArchived");
            """,
            WriteSql.Update<TenantNote>(_db));
        Assert.Equal(
            """
            DELETE FROM "Notes"
            WHERE "Id" = @p0 AND "Notes"."TenantId" = @__ef_filter_TenantId_0 AND NOT ("Notes"."IsArchived");
            """,
            WriteSql.Delete<TenantNote>(_db));
    }

    [Fact]
    [Trait("Requirement", "WRT-9")]
    public void Partial_update_writes_only_the_selected_columns_and_reads_back_generated_ones()
        => Assert.Equal(
            """
            UPDATE "Tickets" SET "Title" = @p0
            WHERE "Id" = @p1 AND "xmin" = @p2
            RETURNING "Summary", "xmin";
            """,
            WriteSql.Update<Ticket, string>(_db, t => t.Title));

    [Fact]
    [Trait("Requirement", "MAP-4")]
    public void Snake_case_names_apply_to_writes()
        => Assert.Equal(
            """
            UPDATE "orders" SET "customer_id" = @p0, "status" = @p1, "total" = @p2, "created_at" = @p3, "is_priority" = @p4, "shipping_days" = @p5
            WHERE "id" = @p6;
            """,
            WriteSql.Update<Order>(Contexts.NpgsqlSnakeCase()));
}

/// <summary>Validation of write calls that fails before any SQL is sent (no database needed).</summary>
public class WriteValidationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly WriteTestContext _db = WriteTestContext.Npgsql();
    private readonly ShopContext _shop = Contexts.Npgsql();

    [Fact]
    [Trait("Requirement", "WRT-9")]
    public async Task Partial_update_rejects_keys_generated_columns_tokens_navigations_and_unmapped_members()
    {
        var ticket = new Ticket();
        var gadget = new Gadget();

        await AssertInvalid("primary key", () => _db.Tickets.UpdateAsync(ticket, t => t.Id, Ct));
        await AssertInvalid("generated by the database", () => _db.Tickets.UpdateAsync(ticket, t => t.Summary, Ct));
        await AssertInvalid("concurrency token", () => _db.Tickets.UpdateAsync(ticket, t => t.Xmin, Ct));
        await AssertInvalid("concurrency token", () => _db.Gadgets.UpdateAsync(gadget, g => g.Version, Ct));
        await AssertInvalid("navigation", () => _shop.Orders.UpdateAsync(new Order(), o => o.Customer, Ct));
        await AssertInvalid("member access", () => _db.Gadgets.UpdateAsync(gadget, g => 42, Ct));
        await AssertInvalid("not a member", () => _db.Gadgets.UpdateAsync(gadget, g => new { g.Name, Other = 42 }, Ct));
        await AssertInvalid("not a mapped property", () => _shop.Customers.UpdateAsync(new Customer { Name = "x" }, c => c.Name.Length, Ct));
        await AssertInvalid("anonymous type", () => _db.Gadgets.UpdateAsync(gadget, g => g.Name.Length > 2, Ct));

        static async Task AssertInvalid(string expected, Func<Task> act)
        {
            var error = await Assert.ThrowsAsync<ArgumentException>(act);
            Assert.Contains(expected, error.Message);
            Assert.Equal("properties", error.ParamName);
        }
    }

    [Fact]
    [Trait("Requirement", "MAP-8")]
    public async Task Keyless_types_cannot_be_updated_or_deleted()
    {
        var summary = new SalesSummary();

        Assert.Contains("keyless", (await Assert.ThrowsAsync<InvalidOperationException>(() => _shop.Set<SalesSummary>().UpdateAsync(summary, Ct))).Message);
        Assert.Contains("keyless", (await Assert.ThrowsAsync<InvalidOperationException>(() => _shop.Set<SalesSummary>().DeleteAsync(summary, Ct))).Message);
        Assert.Contains("keyless", (await Assert.ThrowsAsync<InvalidOperationException>(() => _shop.Set<SalesSummary>().InsertRangeAsync([summary, summary], Ct))).Message);
    }

    [Fact]
    [Trait("Requirement", "WRT-2")]
    public async Task InsertRange_rejects_null_elements_and_ignores_empty_input()
    {
        var error = await Assert.ThrowsAsync<ArgumentException>(() => _shop.Orders.InsertRangeAsync([new Order(), null!], Ct));
        Assert.Contains("index 1", error.Message);

        // Empty input is a no-op: no connection is opened (the configured host does not exist).
        await _shop.Orders.InsertRangeAsync([], Ct);
        await _shop.Orders.InsertRangeAsync(Enumerable.Empty<Order>(), Ct);
    }

    [Fact]
    [Trait("Requirement", "WRT-3")]
    public async Task Null_arguments_throw()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _shop.Orders.InsertAsync(null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _shop.Orders.UpdateAsync(null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _shop.Orders.DeleteAsync(null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _shop.Orders.InsertRangeAsync(null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _shop.Orders.UpdateAsync(new Order(), (Expression<Func<Order, object>>)null!, Ct));
    }

    [Fact]
    [Trait("Requirement", "WRT-3")]
    public async Task Entities_without_updatable_columns_cannot_be_updated()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _shop.ProductTags.UpdateAsync(new ProductTag(), Ct));

        Assert.Contains("no columns that UpdateAsync can write", error.Message);
    }

    [Fact]
    [Trait("Requirement", "FLT-5")]
    public async Task Write_filters_that_use_navigations_are_not_supported_yet()
    {
        await using var db = new NavigationFilterContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);

        // A model error (W-13), so it shows up before any write, e.g. on the first query.
        var error = Assert.Throws<InvalidOperationException>(() => db.Items.Where(i => i.Id > 0).ToQueryString());

        Assert.Contains("'Owner'", error.Message);
        Assert.Contains("navigation", error.Message);
        Assert.Contains("applyToWrites", error.Message);
        Assert.Contains("model for context", error.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Items.DeleteAsync(new NavigationFiltered(), Ct));
    }

    [Fact]
    [Trait("Requirement", "VAL-2")]
    public async Task A_null_required_complex_property_is_an_error()
    {
        var customer = new Customer { Name = "x", Address = null! };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _shop.Customers.UpdateAsync(customer, Ct));

        Assert.Contains("'Customer.Address' is null", error.Message);
    }
}
