using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

/// <summary>W-5: derived tables joined into ExecuteUpdate/ExecuteDelete are parenthesised and aliased.</summary>
public sealed class SetBasedSqlTests
{
    [Fact]
    public void PostgreSql_delete_joined_to_a_filtered_subquery()
    {
        using var db = WritesUnitContext.Sql(sqlServer: false);

        Assert.Equal(
            """
            DELETE FROM "Orders" AS "w"
            USING (
                SELECT "w0"."Id", "w0"."Name", "w0"."IsBlocked", "w0"."IsDeleted"
                FROM "Customers" AS "w0"
                WHERE "w0"."IsBlocked"
            ) AS "w1"
            WHERE "w"."CustomerId" = "w1"."Id";
            """,
            db.Orders.Join(db.Customers.Where(c => c.IsBlocked), o => o.CustomerId, c => c.Id, (o, c) => o).DeleteSql());
    }

    [Fact]
    public void PostgreSql_update_joined_to_a_filtered_subquery()
    {
        using var db = WritesUnitContext.Sql(sqlServer: false);

        Assert.Equal(
            """
            -- @__Value_0='0'

            UPDATE "Orders" AS "w"
            SET "Total" = @__Value_0
            FROM (
                SELECT "w0"."Id", "w0"."Name", "w0"."IsBlocked", "w0"."IsDeleted"
                FROM "Customers" AS "w0"
                WHERE "w0"."IsBlocked"
            ) AS "w1"
            WHERE "w"."CustomerId" = "w1"."Id";
            """,
            db.Orders.Join(db.Customers.Where(c => c.IsBlocked), o => o.CustomerId, c => c.Id, (o, c) => o).UpdateSql(s => s.SetProperty(o => o.Total, 0)));
    }

    [Fact]
    public void SqlServer_delete_and_update_joined_to_a_filtered_subquery()
    {
        using var db = WritesUnitContext.Sql(sqlServer: true);

        Assert.Equal(
            """
            DELETE FROM [w]
            FROM [Orders] AS [w]
            INNER JOIN (
                SELECT [w0].[Id], [w0].[Name], [w0].[IsBlocked], [w0].[IsDeleted]
                FROM [Customers] AS [w0]
                WHERE [w0].[IsBlocked] = CAST(1 AS bit)
            ) AS [w1] ON [w].[CustomerId] = [w1].[Id];
            SELECT @@ROWCOUNT;
            """,
            db.Orders.Join(db.Customers.Where(c => c.IsBlocked), o => o.CustomerId, c => c.Id, (o, c) => o).DeleteSql());
        Assert.Equal(
            """
            DECLARE @__Value_0 int = 0;

            UPDATE [w]
            SET [w].[Total] = @__Value_0
            FROM [Orders] AS [w]
            INNER JOIN (
                SELECT [w0].[Id], [w0].[Name], [w0].[IsBlocked], [w0].[IsDeleted]
                FROM [Customers] AS [w0]
                WHERE [w0].[IsBlocked] = CAST(1 AS bit)
            ) AS [w1] ON [w].[CustomerId] = [w1].[Id];
            SELECT @@ROWCOUNT;
            """,
            db.Orders.Join(db.Customers.Where(c => c.IsBlocked), o => o.CustomerId, c => c.Id, (o, c) => o).UpdateSql(s => s.SetProperty(o => o.Total, 0)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Joined_entity_with_a_global_query_filter_is_a_parenthesised_derived_table(bool sqlServer)
    {
        using var db = WritesUnitFilteredContext.Sql(sqlServer);

        var sql = db.Orders.Join(db.Customers, o => o.CustomerId, c => c.Id, (o, c) => o).DeleteSql();

        Assert.Contains(sqlServer ? "INNER JOIN (\n    SELECT [w0].[Id]" : "USING (\n    SELECT \"w0\".\"Id\"", sql, StringComparison.Ordinal);
        Assert.Contains(sqlServer ? ") AS [w1] ON [w].[CustomerId] = [w1].[Id];" : ") AS \"w1\"\nWHERE \"w\".\"CustomerId\" = \"w1\".\"Id\";", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Navigation_values_with_an_optional_navigation_name_the_real_reason(bool sqlServer)
    {
        using var db = WritesUnitContext.Sql(sqlServer);

        var error = Assert.Throws<InvalidOperationException>(() => db.Notes.UpdateSql(s => s.SetProperty(n => n.Text, n => n.Customer!.Name)));

        Assert.Contains("outer or lateral join", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("paging", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DISTINCT", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Navigation_values_with_paging_name_paging()
    {
        using var db = WritesUnitContext.Sql(sqlServer: false);

        var error = Assert.Throws<InvalidOperationException>(() => db.Orders.OrderBy(o => o.Id).Take(3).UpdateSql(s => s.SetProperty(o => o.Note, o => o.Customer!.Name)));

        Assert.Contains("paging (Skip/Take)", error.Message, StringComparison.Ordinal);
    }
}
