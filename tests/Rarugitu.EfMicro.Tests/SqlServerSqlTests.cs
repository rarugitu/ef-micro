namespace Rarugitu.EfMicro.Tests;

/// <summary>Exact SQL text for SQL Server (ARCHITECTURE.md §9: the main safety net, as SQL Server can't run here).</summary>
[Collection(PlanCacheCollection.Name)]
public class SqlServerSqlTests
{
    private readonly ShopContext _db = Contexts.SqlServer();

    [Fact]
    public void Where_order_skip_take_with_captured_variables()
    {
        var minTotal = 10m;
        var status = OrderStatus.Paid;

        var sql = _db.Orders
            .Where(o => o.Total > minTotal && o.Status == status && !o.IsPriority)
            .OrderBy(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .Skip(20)
            .Take(10)
            .ToQueryString();

        Assert.Equal(
            """
            DECLARE @__minTotal_0 decimal(18,2) = 10.0;
            DECLARE @__status_1 nvarchar(20) = N'Paid';
            DECLARE @__p_2 int = 20;
            DECLARE @__p_3 int = 10;

            SELECT [o].[Id], [o].[CustomerId], [o].[Status], [o].[Total], [o].[CreatedAt], [o].[IsPriority], [o].[ShippingDays]
            FROM [Orders] AS [o]
            WHERE [o].[Total] > @__minTotal_0 AND [o].[Status] = @__status_1 AND [o].[IsPriority] = CAST(0 AS bit) AND @__p_3 > 0
            ORDER BY [o].[CreatedAt], [o].[Id] DESC
            OFFSET @__p_2 ROWS FETCH NEXT CASE
                WHEN @__p_3 > 0 THEN @__p_3
                ELSE 1
            END ROWS ONLY
            """,
            sql);
    }

    [Fact]
    public void Take_without_skip_uses_top()
    {
        var sql = _db.Products.Where(p => p.IsActive).Take(5).ToQueryString();

        Assert.Equal(
            """
            DECLARE @__p_0 int = 5;

            SELECT TOP(@__p_0) [p].[ProductId], [p].[product_name], [p].[Price], [p].[IsActive], [p].[Category]
            FROM [Products] AS [p]
            WHERE [p].[IsActive] = CAST(1 AS bit)
            """,
            sql);
    }

    [Fact]
    public void Skip_without_order_by_orders_by_constant()
    {
        var sql = _db.Products.Skip(10).ToQueryString();

        Assert.Equal(
            """
            DECLARE @__p_0 int = 10;

            SELECT [p].[ProductId], [p].[product_name], [p].[Price], [p].[IsActive], [p].[Category]
            FROM [Products] AS [p]
            ORDER BY (SELECT 1)
            OFFSET @__p_0 ROWS
            """,
            sql);
    }

    [Fact]
    public void Paging_values_are_parameters_so_pages_share_a_plan()
    {
        var page2 = _db.Products.OrderBy(p => p.ProductId).Skip(40).Take(20).ToQueryString();
        var plans = _db.CompiledPlans();
        var page3 = _db.Products.OrderBy(p => p.ProductId).Skip(60).Take(20).ToQueryString();

        Assert.Equal(
            """
            DECLARE @__p_0 int = 40;
            DECLARE @__p_1 int = 20;

            SELECT [p].[ProductId], [p].[product_name], [p].[Price], [p].[IsActive], [p].[Category]
            FROM [Products] AS [p]
            WHERE @__p_1 > 0
            ORDER BY [p].[ProductId]
            OFFSET @__p_0 ROWS FETCH NEXT CASE
                WHEN @__p_1 > 0 THEN @__p_1
                ELSE 1
            END ROWS ONLY
            """,
            page2);
        Assert.StartsWith("DECLARE @__p_0 int = 60;", page3);
        Assert.Equal(plans, _db.CompiledPlans());
    }

    [Fact]
    public void FirstOrDefault_with_predicate_takes_one_row()
    {
        var id = 7;

        var sql = _db.Products.Sql(q => q.FirstOrDefault(p => p.ProductId == id));

        Assert.Equal(
            """
            DECLARE @__id_0 int = 7;

            SELECT TOP(1) [p].[ProductId], [p].[product_name], [p].[Price], [p].[IsActive], [p].[Category]
            FROM [Products] AS [p]
            WHERE [p].[ProductId] = @__id_0
            """,
            sql);
    }

    [Fact]
    public void Single_takes_two_rows_to_detect_duplicates()
    {
        var sql = _db.Products.Sql(q => q.Single(p => p.Name == "Pen"));

        Assert.Equal(
            """
            DECLARE @__0 nvarchar(4000) = N'Pen';

            SELECT TOP(2) [p].[ProductId], [p].[product_name], [p].[Price], [p].[IsActive], [p].[Category]
            FROM [Products] AS [p]
            WHERE [p].[product_name] = @__0
            """,
            sql);
    }

    [Fact]
    public void Count_and_LongCount()
    {
        Assert.Equal(
            """
            DECLARE @__0 decimal(10,3) = 5.0;

            SELECT COUNT(*)
            FROM [Products] AS [p]
            WHERE [p].[Price] > @__0
            """,
            _db.Products.Sql(q => q.Count(p => p.Price > 5)));

        Assert.Equal(
            """
            SELECT COUNT_BIG(*)
            FROM [Products] AS [p]
            """,
            _db.Products.Sql(q => q.LongCount()));
    }

    [Fact]
    public void Count_drops_ordering()
    {
        Assert.Equal(
            """
            SELECT COUNT(*)
            FROM [Products] AS [p]
            """,
            _db.Products.OrderBy(p => p.Name).Sql(q => q.Count()));
    }

    [Fact]
    public void Enum_stored_as_string_compares_with_string_literal()
    {
        var sql = _db.Orders.Where(o => o.Status == OrderStatus.Shipped).Sql(q => q.Count());

        Assert.Equal(
            """
            SELECT COUNT(*)
            FROM [Orders] AS [o]
            WHERE [o].[Status] = N'Shipped'
            """,
            sql);
    }

    [Fact]
    public void Complex_type_members_map_to_prefixed_columns()
    {
        var sql = _db.Customers.Where(c => c.Address.City == "Oslo" && c.Email != null).ToQueryString();

        Assert.Equal(
            """
            DECLARE @__0 nvarchar(4000) = N'Oslo';

            SELECT [c].[Id], [c].[Name], [c].[Email], [c].[Address_City], [c].[Address_PostCode]
            FROM [Customers] AS [c]
            WHERE [c].[Address_City] = @__0 AND [c].[Email] IS NOT NULL
            """,
            sql);
    }

    [Fact]
    public void Boolean_predicates_become_search_conditions()
    {
        var sql = _db.Orders.Where(o => o.IsPriority || (!o.IsPriority && o.Total > 100)).Sql(q => q.Count());

        Assert.Equal(
            """
            DECLARE @__0 decimal(18,2) = 100.0;

            SELECT COUNT(*)
            FROM [Orders] AS [o]
            WHERE [o].[IsPriority] = CAST(1 AS bit) OR ([o].[IsPriority] = CAST(0 AS bit) AND [o].[Total] > @__0)
            """,
            sql);
    }

    [Fact]
    public void TagWith_adds_comment()
    {
        var sql = _db.Products.TagWith("List products").Take(1).ToQueryString();

        Assert.Equal(
            """
            DECLARE @__p_0 int = 1;

            -- List products

            SELECT TOP(@__p_0) [p].[ProductId], [p].[product_name], [p].[Price], [p].[IsActive], [p].[Category]
            FROM [Products] AS [p]
            """,
            sql);
    }

    [Fact]
    public void Insert_reads_back_identity_with_output()
    {
        Assert.Equal(
            """
            INSERT INTO [Orders] ([CustomerId], [Status], [Total], [CreatedAt], [IsPriority], [ShippingDays])
            OUTPUT INSERTED.[Id]
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5);
            """,
            _db.InsertSql<Order>());
    }

    [Fact]
    public void Insert_without_generated_values_has_no_output()
    {
        Assert.Equal(
            """
            INSERT INTO [ProductTags] ([ProductId], [Tag])
            VALUES (@p0, @p1);
            SELECT @@ROWCOUNT;
            """,
            _db.InsertSql<ProductTag>());
    }

    [Fact]
    public void Insert_with_client_generated_guid_key_sends_the_key()
    {
        Assert.Equal(
            """
            INSERT INTO [Payments] ([Id], [Amount])
            VALUES (@p0, @p1);
            SELECT @@ROWCOUNT;
            """,
            _db.InsertSql<Payment>());
    }

    [Fact]
    public void Insert_into_table_with_trigger_uses_output_into_table_variable()
    {
        using var db = new TriggerContext(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

        Assert.Equal(
            """
            DECLARE @inserted0 TABLE ([Id] int);
            INSERT INTO [Audited] ([Name])
            OUTPUT INSERTED.[Id]
            INTO @inserted0
            VALUES (@p0);
            SELECT [t].[Id], [t].[Version] FROM [Audited] AS [t] INNER JOIN @inserted0 AS [i] ON [t].[Id] = [i].[Id];
            """,
            db.InsertSql<Audited>());
    }

    public class Audited
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";

        [System.ComponentModel.DataAnnotations.Timestamp]
        public byte[]? Version { get; set; }
    }

    private sealed class TriggerContext(MicroContextOptions options) : MicroContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Audited>().ToTable("Audited", t => t.HasTrigger("trg_audit"));
    }
}
