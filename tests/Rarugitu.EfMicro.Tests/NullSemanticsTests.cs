namespace Rarugitu.EfMicro.Tests;

/// <summary>C# null semantics in SQL (QRY-7).</summary>
public class NullSemanticsTests
{
    [Fact]
    public void Comparing_with_null_uses_is_null()
    {
        using var db = Contexts.Npgsql();

        Assert.Equal(
            """
            SELECT COUNT(*)::int
            FROM "Products" AS "p"
            WHERE "p"."Category" IS NULL
            """,
            db.Products.Sql(q => q.Count(p => p.Category == null)));
    }

    [Fact]
    public void Nullable_column_equals_nullable_parameter_matches_nulls()
    {
        using var db = Contexts.Npgsql();
        string? category = null;

        Assert.Equal(
            """
            -- @__category_0='NULL'

            SELECT COUNT(*)::int
            FROM "Products" AS "p"
            WHERE "p"."Category" = @__category_0 OR ("p"."Category" IS NULL AND @__category_0 IS NULL)
            """,
            db.Products.Sql(q => q.Count(p => p.Category == category)));
    }

    [Fact]
    public void Nullable_column_not_equal_to_nullable_parameter()
    {
        using var db = Contexts.Npgsql();
        string? category = "Pens";

        Assert.Equal(
            """
            -- @__category_0='Pens'

            SELECT COUNT(*)::int
            FROM "Products" AS "p"
            WHERE ("p"."Category" <> @__category_0 OR "p"."Category" IS NULL OR @__category_0 IS NULL) AND ("p"."Category" IS NOT NULL OR @__category_0 IS NOT NULL)
            """,
            db.Products.Sql(q => q.Count(p => p.Category != category)));
    }

    [Fact]
    public void Nullable_column_not_equal_to_non_nullable_value_includes_nulls()
    {
        using var db = Contexts.SqlServer();
        var days = 3;

        Assert.Equal(
            """
            DECLARE @__days_0 int = 3;

            SELECT COUNT(*)
            FROM [Orders] AS [o]
            WHERE [o].[ShippingDays] <> @__days_0 OR [o].[ShippingDays] IS NULL
            """,
            db.Orders.Sql(q => q.Count(o => o.ShippingDays != days)));
    }

    [Fact]
    public void Non_nullable_columns_compare_directly()
    {
        using var db = Contexts.SqlServer();
        var name = "Pen";

        Assert.Equal(
            """
            DECLARE @__name_0 nvarchar(4000) = N'Pen';

            SELECT COUNT(*)
            FROM [Products] AS [p]
            WHERE [p].[product_name] = @__name_0
            """,
            db.Products.Sql(q => q.Count(p => p.Name == name)));
    }
}
