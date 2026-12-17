using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

/// <summary>W-7: ExecuteUpdate increments application-managed version counters (CON-2) unless it sets them itself.</summary>
public sealed class SetBasedVersionCounterTests
{
    [Fact]
    public void PostgreSql_ExecuteUpdate_increments_the_version_counter()
    {
        using var db = WritesUnitContext.Sql(sqlServer: false);

        Assert.Equal(
            """
            -- @__Value_0='x'

            UPDATE "Versioned" AS "w"
            SET "Name" = @__Value_0, "Version" = "w"."Version" + 1
            WHERE "w"."Id" > 5;
            """,
            db.Versioned.Where(v => v.Id > 5).UpdateSql(s => s.SetProperty(v => v.Name, "x")));
    }

    [Fact]
    public void SqlServer_ExecuteUpdate_increments_the_version_counter_also_in_the_key_subquery_form()
    {
        using var db = WritesUnitContext.Sql(sqlServer: true);

        Assert.Equal(
            """
            DECLARE @__Value_0 nvarchar(4000) = N'x';

            UPDATE [w]
            SET [w].[Name] = @__Value_0, [w].[Version] = [w].[Version] + 1
            FROM [Versioned] AS [w]
            WHERE [w].[Id] > 5;
            SELECT @@ROWCOUNT;
            """,
            db.Versioned.Where(v => v.Id > 5).UpdateSql(s => s.SetProperty(v => v.Name, "x")));

        var paged = db.Versioned.OrderBy(v => v.Id).Take(2).UpdateSql(s => s.SetProperty(v => v.Name, "x"));
        Assert.Contains("[w0].[Version] = [w0].[Version] + 1", paged, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_explicit_SetProperty_of_the_counter_is_not_incremented(bool sqlServer)
    {
        using var db = WritesUnitContext.Sql(sqlServer);

        var sql = db.Versioned.UpdateSql(s => s.SetProperty(v => v.Version, 0).SetProperty(v => v.Name, "x"));

        Assert.DoesNotContain("+ 1", sql, StringComparison.Ordinal);
        Assert.Equal(1, sql.Split("Version\"] =").Length - 1 + sql.Split("\"Version\" =").Length - 1 + sql.Split("[Version] =").Length - 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Long_counters_are_incremented_too_and_entities_without_counters_are_unchanged(bool sqlServer)
    {
        using var db = WritesUnitContext.Sql(sqlServer);

        Assert.Contains("Version\" + 1", db.BigVersioned.UpdateSql(s => s.SetProperty(v => v.Name, "x")).Replace("]", "\"", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("+ 1", db.Plain.UpdateSql(s => s.SetProperty(p => p.Name, "x")), StringComparison.Ordinal);
    }
}
