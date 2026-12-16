namespace Rarugitu.EfMicro.Tests.Queries;

/// <summary>How local collections become parameters (QRY-9) and how that keeps the plan cache small (QRY-10).</summary>
[Collection(PlanCacheCollection.Name)]
public sealed class CollectionParameterSqlTests
{
    private static string Where(LibraryContext db, IEnumerable<int> ids)
        => db.Authors.Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToQueryString();

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public void SqlServer_pads_parameter_lists_to_powers_of_two()
    {
        var three = Where(LibraryContexts.SqlServer(), [1, 2, 3]);
        var four = Where(LibraryContexts.SqlServer(), [1, 2, 3, 4]);
        var five = Where(LibraryContexts.SqlServer(), [1, 2, 3, 4, 5]);

        Assert.EndsWith("WHERE [a].[Id] IN (@__ids_0_0, @__ids_0_1, @__ids_0_2, @__ids_0_3)", three);
        Assert.Contains("DECLARE @__ids_0_3 int = 3;", three);
        Assert.EndsWith("WHERE [a].[Id] IN (@__ids_0_0, @__ids_0_1, @__ids_0_2, @__ids_0_3)", four);
        Assert.EndsWith(
            "WHERE [a].[Id] IN (@__ids_0_0, @__ids_0_1, @__ids_0_2, @__ids_0_3, @__ids_0_4, @__ids_0_5, @__ids_0_6, @__ids_0_7)",
            five);
    }

    [Fact]
    [Trait("Requirement", "QRY-9")]
    [Trait("Requirement", "QRY-10")]
    public void SqlServer_binds_every_value_when_a_padded_text_is_reused_for_another_count()
    {
        // 3 values render 4 parameters (the last repeated); 4 values reuse that cached text and must bind all four.
        using var db = LibraryContexts.SqlServer();
        _ = Where(db, [1, 2, 3]);

        Assert.Equal(
            """
            DECLARE @__ids_0_0 int = 1;
            DECLARE @__ids_0_1 int = 2;
            DECLARE @__ids_0_2 int = 3;
            DECLARE @__ids_0_3 int = 4;

            SELECT [a].[Id]
            FROM [Authors] AS [a]
            WHERE [a].[Id] IN (@__ids_0_0, @__ids_0_1, @__ids_0_2, @__ids_0_3)
            """,
            Where(db, [1, 2, 3, 4]));
        Assert.Equal(
            """
            DECLARE @__ids_0_0 int = 7;
            DECLARE @__ids_0_1 int = 8;
            DECLARE @__ids_0_2 int = 9;
            DECLARE @__ids_0_3 int = 9;

            SELECT [a].[Id]
            FROM [Authors] AS [a]
            WHERE [a].[Id] IN (@__ids_0_0, @__ids_0_1, @__ids_0_2, @__ids_0_3)
            """,
            Where(db, [7, 8, 9]));
    }

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public void SqlServer_falls_back_to_OPENJSON_above_the_parameter_limit()
    {
        var sql = Where(LibraryContexts.SqlServer(), Enumerable.Range(1, 2_500));

        Assert.Contains("OPENJSON(", sql);
        Assert.Contains("WITH ([value] int '$')", sql);
        Assert.DoesNotContain("@__ids_0_1,", sql);
    }

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public void PostgreSql_sends_one_array_parameter_whatever_the_size()
    {
        var small = Where(LibraryContexts.Npgsql(), [1, 2]);
        var large = Where(LibraryContexts.Npgsql(), Enumerable.Range(1, 5_000));

        Assert.EndsWith("WHERE \"a\".\"Id\" = ANY (@__ids_0)", small);
        Assert.EndsWith("WHERE \"a\".\"Id\" = ANY (@__ids_0)", large);
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void Different_collection_values_and_sizes_reuse_one_plan()
    {
        using var db = LibraryContexts.SqlServer();
        _ = Where(db, [1]);
        var before = db.PlanCount();

        _ = Where(db, [1, 2, 3]);
        _ = Where(db, Enumerable.Range(1, 100));
        _ = Where(db, Enumerable.Range(1, 3_000));
        _ = Where(LibraryContexts.SqlServer(), [7]);

        Assert.Equal(before, db.PlanCount());
    }
}
