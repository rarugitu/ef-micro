namespace Rarugitu.EfMicro.Tests;

/// <summary>Exact SQL text for PostgreSQL.</summary>
public class PostgreSqlSqlTests
{
    private readonly ShopContext _db = Contexts.Npgsql();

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
            -- @__minTotal_0='10'
            -- @__status_1='Paid'
            -- @__p_2='20'
            -- @__p_3='10'

            SELECT "o"."Id", "o"."CustomerId", "o"."Status", "o"."Total", "o"."CreatedAt", "o"."IsPriority", "o"."ShippingDays"
            FROM "Orders" AS "o"
            WHERE "o"."Total" > @__minTotal_0 AND "o"."Status" = @__status_1 AND NOT ("o"."IsPriority")
            ORDER BY "o"."CreatedAt", "o"."Id" DESC
            LIMIT @__p_3 OFFSET @__p_2
            """,
            sql);
    }

    [Fact]
    public void Take_uses_limit()
    {
        var sql = _db.Products.Where(p => p.IsActive).Take(5).ToQueryString();

        Assert.Equal(
            """
            -- @__p_0='5'

            SELECT "p"."ProductId", "p"."product_name", "p"."Price", "p"."IsActive", "p"."Category"
            FROM "Products" AS "p"
            WHERE "p"."IsActive"
            LIMIT @__p_0
            """,
            sql);
    }

    [Fact]
    public void Skip_uses_offset()
    {
        Assert.Equal(
            """
            -- @__p_0='10'

            SELECT "p"."ProductId", "p"."product_name", "p"."Price", "p"."IsActive", "p"."Category"
            FROM "Products" AS "p"
            OFFSET @__p_0
            """,
            _db.Products.Skip(10).ToQueryString());
    }

    [Fact]
    public void FirstOrDefault_with_predicate_takes_one_row()
    {
        var id = 7;

        Assert.Equal(
            """
            -- @__id_0='7'

            SELECT "p"."ProductId", "p"."product_name", "p"."Price", "p"."IsActive", "p"."Category"
            FROM "Products" AS "p"
            WHERE "p"."ProductId" = @__id_0
            LIMIT 1
            """,
            _db.Products.Sql(q => q.FirstOrDefault(p => p.ProductId == id)));
    }

    [Fact]
    public void Count_casts_to_int_and_LongCount_does_not()
    {
        Assert.Equal(
            """
            -- @__0='5'

            SELECT COUNT(*)::int
            FROM "Products" AS "p"
            WHERE "p"."Price" > @__0
            """,
            _db.Products.Sql(q => q.Count(p => p.Price > 5)));

        Assert.Equal(
            """
            SELECT COUNT(*)
            FROM "Products" AS "p"
            """,
            _db.Products.Sql(q => q.LongCount()));
    }

    [Fact]
    public void Snake_case_naming_convention_applies_to_tables_and_columns()
    {
        using var db = Contexts.NpgsqlSnakeCase();

        Assert.Equal(
            """
            -- @__0='Oslo'

            SELECT "c"."id", "c"."name", "c"."email", "c"."address_city", "c"."address_post_code"
            FROM "customers" AS "c"
            WHERE "c"."address_city" = @__0
            """,
            db.Customers.Where(c => c.Address.City == "Oslo").ToQueryString());
    }

    [Fact]
    public void Insert_reads_back_identity_with_returning()
    {
        Assert.Equal(
            """
            INSERT INTO "Orders" ("CustomerId", "Status", "Total", "CreatedAt", "IsPriority", "ShippingDays")
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5)
            RETURNING "Id";
            """,
            _db.InsertSql<Order>());
    }

    [Fact]
    public void Insert_reads_back_xmin_row_version()
    {
        using var db = new XminContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);

        Assert.Equal(
            """
            INSERT INTO "Documents" ("Title")
            VALUES (@p0)
            RETURNING "Id", "xmin";
            """,
            db.InsertSql<Document>());
    }

    public class Document
    {
        public int Id { get; set; }

        public string Title { get; set; } = "";

        [System.ComponentModel.DataAnnotations.Timestamp]
        public uint Version { get; set; }
    }

    private sealed class XminContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Document> Documents { get; set; } = null!;
    }
}
