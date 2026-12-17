using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

/// <summary>W-9: TagWith comments are emitted on ExecuteUpdate/ExecuteDelete (QRY-12).</summary>
public sealed class SetBasedTagTests
{
    [Fact]
    public void PostgreSql_ExecuteDelete_and_ExecuteUpdate_carry_their_tags()
    {
        using var db = WritesUnitContext.Sql(sqlServer: false);

        Assert.Equal(
            """
            -- purge
            -- second line

            DELETE FROM "Orders" AS "w"
            WHERE "w"."Total" = 0;
            """,
            db.Orders.TagWith("purge").TagWith("second line").Where(o => o.Total == 0).DeleteSql());
        Assert.Equal(
            """
            -- @__Value_0='NULL'

            -- reset

            UPDATE "Orders" AS "w"
            SET "Note" = @__Value_0
            WHERE "w"."Total" = 0;
            """,
            db.Orders.Where(o => o.Total == 0).TagWith("reset").UpdateSql(s => s.SetProperty(o => o.Note, (string?)null)));
    }

    [Fact]
    public void SqlServer_ExecuteDelete_and_ExecuteUpdate_carry_their_tags()
    {
        using var db = WritesUnitContext.Sql(sqlServer: true);

        Assert.Equal(
            """
            -- purge

            DELETE FROM [w]
            FROM [Orders] AS [w]
            WHERE [w].[Total] = 0;
            SELECT @@ROWCOUNT;
            """,
            db.Orders.TagWith("purge").Where(o => o.Total == 0).DeleteSql());
        Assert.Equal(
            """
            DECLARE @__Value_0 nvarchar(4000) = NULL;

            -- reset

            UPDATE [w]
            SET [w].[Note] = @__Value_0
            FROM [Orders] AS [w]
            WHERE [w].[Total] = 0;
            SELECT @@ROWCOUNT;
            """,
            db.Orders.Where(o => o.Total == 0).TagWith("reset").UpdateSql(s => s.SetProperty(o => o.Note, (string?)null)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tags_are_kept_when_the_rows_are_matched_by_a_key_subquery(bool sqlServer)
    {
        using var db = WritesUnitContext.Sql(sqlServer);

        var sql = db.Orders.TagWith("first three").OrderBy(o => o.Id).Take(3).DeleteSql();

        Assert.StartsWith("-- first three\n\nDELETE FROM ", sql[sql.IndexOf("-- first three", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Equal(1, sql.Split("first three").Length - 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tag_line_breaks_and_comment_markers_stay_in_comments(bool sqlServer)
    {
        using var db = WritesUnitContext.Sql(sqlServer);

        var sql = db.Orders.TagWith("a\nb */ c").Where(o => o.Total == 0).DeleteSql();

        Assert.StartsWith("-- a\n-- b * / c\n\nDELETE FROM ", sql, StringComparison.Ordinal);
    }
}
