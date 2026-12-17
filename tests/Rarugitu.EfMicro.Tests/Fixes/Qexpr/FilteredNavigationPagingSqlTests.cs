namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>
/// Q-8 with paging: the INNER JOIN of a required navigation to a filtered entity applies to the page's rows (the paged
/// query becomes a derived table first), as in EF Core.
/// </summary>
public sealed class FilteredNavigationPagingSqlTests
{
    [Theory]
    [InlineData("PostgreSql", "    LIMIT @__p_0\n) AS \"q0\"\nINNER JOIN (\n    SELECT \"q1\".\"Id\", \"q1\".\"Title\", \"q1\".\"IsDeleted\"\n    FROM \"Docs\" AS \"q1\"\n    WHERE NOT (\"q1\".\"IsDeleted\")\n) AS \"q2\" ON \"q0\".\"DocId\" = \"q2\".\"Id\"")]
    [InlineData("SqlServer", "    ORDER BY [q].[Id]\n) AS [q0]\nINNER JOIN (\n    SELECT [q1].[Id], [q1].[Title], [q1].[IsDeleted]\n    FROM [Docs] AS [q1]\n    WHERE [q1].[IsDeleted] = CAST(0 AS bit)\n) AS [q2] ON [q0].[DocId] = [q2].[Id]")]
    public void A_navigation_after_Take_joins_the_page(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.DocRefs.OrderBy(r => r.Id).Take(2).Select(r => new { r.Id, r.Doc.Title }).ToQueryString();

        Assert.Contains(expected, sql);
        Assert.Contains(provider == "SqlServer" ? "SELECT TOP(@__p_0) [q].[Id], [q].[DocId]" : "SELECT \"q\".\"Id\", \"q\".\"DocId\"\n    FROM \"DocRefs\"", sql);
    }

    [Theory]
    [InlineData("PostgreSql", "    LIMIT @__p_1 OFFSET @__p_0\n) AS \"q0\"\nINNER JOIN (")]
    [InlineData("SqlServer", "    END ROWS ONLY\n) AS [q0]\nINNER JOIN (")]
    public void Include_after_Skip_and_Take_joins_the_page(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.DocRefs.Include(r => r.Doc).OrderBy(r => r.Id).Skip(1).Take(2).ToQueryString();

        Assert.Contains(expected, sql);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Paged_queries_without_a_filtered_required_join_are_not_wrapped(string provider)
    {
        using var db = QxuContext.Create(provider);

        var plain = db.DocRefs.OrderBy(r => r.Id).Take(2).Select(r => new { r.Id, r.DocId }).ToQueryString();
        var unfiltered = db.DocRefs.IgnoreQueryFilters().OrderBy(r => r.Id).Take(2).Select(r => new { r.Id, r.Doc.Title }).ToQueryString();

        Assert.DoesNotContain("FROM (", plain);
        Assert.DoesNotContain("FROM (", unfiltered);
        Assert.Contains("INNER JOIN " + (provider == "SqlServer" ? "[Docs]" : "\"Docs\""), unfiltered);
    }

    [Theory]
    [InlineData("PostgreSql", false, "LEFT JOIN LATERAL (", "LIMIT 1", ") AS \"q4\" ON TRUE")]
    [InlineData("PostgreSql", true, "JOIN LATERAL (", "LIMIT 1", ") AS \"q4\" ON TRUE")]
    [InlineData("SqlServer", false, "OUTER APPLY (", "SELECT TOP(1)", ") AS [q4]")]
    [InlineData("SqlServer", true, "CROSS APPLY (", "SELECT TOP(1)", ") AS [q4]")]
    public void Included_elements_are_joined_to_a_filtered_principal_inside_the_collection_query(string provider, bool split, string apply, string page, string end)
    {
        using var db = QxuContext.Create(provider);
        var query = db.Docs.Include(d => d.Refs.OrderBy(r => r.Id).Take(1)).ThenInclude(r => r.Doc);

        var sql = (split ? query.AsSplitQuery() : query).ToQueryString();

        // The element page is taken, then elements whose Doc is filtered out are dropped, inside the APPLY.
        var start = sql.IndexOf(apply, StringComparison.Ordinal);
        var paged = sql.IndexOf(page, start, StringComparison.Ordinal);
        var joined = sql.IndexOf("INNER JOIN (", paged, StringComparison.Ordinal);
        var finish = sql.IndexOf(end, start, StringComparison.Ordinal);
        Assert.True(start >= 0 && paged > start && joined > paged && finish > joined, sql);
    }

    /// <summary>
    /// The INNER JOIN that drops elements with a filtered-out principal inside the collection's query also projects the
    /// principal's columns, and the included reference is read from them: the filtered table is joined once, not a
    /// second time outside the collection to read its values.
    /// </summary>
    [Theory]
    [InlineData("PostgreSql", false, """
        SELECT "q"."Id", "q"."Title", "q"."IsDeleted", "q3"."Id", "q3"."DocId", "q3"."Id0", "q3"."Title", "q3"."IsDeleted"
        FROM "Docs" AS "q"
        LEFT JOIN LATERAL (
            SELECT "q0"."Id", "q0"."DocId", "q2"."Id" AS "Id0", "q2"."Title", "q2"."IsDeleted"
            FROM "DocRefs" AS "q0"
            INNER JOIN (
                SELECT "q1"."Id", "q1"."Title", "q1"."IsDeleted"
                FROM "Docs" AS "q1"
                WHERE NOT ("q1"."IsDeleted")
            ) AS "q2" ON "q0"."DocId" = "q2"."Id"
            WHERE "q"."Id" = "q0"."DocId"
        ) AS "q3" ON TRUE
        WHERE NOT ("q"."IsDeleted")
        ORDER BY "q"."Id", "q3"."Id"
        """)]
    [InlineData("PostgreSql", true, """
        SELECT "q"."Id", "q"."Title", "q"."IsDeleted"
        FROM "Docs" AS "q"
        WHERE NOT ("q"."IsDeleted")
        ORDER BY "q"."Id"

        SELECT "q"."Id", "q3"."Id", "q3"."DocId", "q3"."Id0", "q3"."Title", "q3"."IsDeleted"
        FROM "Docs" AS "q"
        JOIN LATERAL (
            SELECT "q0"."Id", "q0"."DocId", "q2"."Id" AS "Id0", "q2"."Title", "q2"."IsDeleted"
            FROM "DocRefs" AS "q0"
            INNER JOIN (
                SELECT "q1"."Id", "q1"."Title", "q1"."IsDeleted"
                FROM "Docs" AS "q1"
                WHERE NOT ("q1"."IsDeleted")
            ) AS "q2" ON "q0"."DocId" = "q2"."Id"
            WHERE "q"."Id" = "q0"."DocId"
        ) AS "q3" ON TRUE
        WHERE NOT ("q"."IsDeleted")
        ORDER BY "q"."Id", "q3"."Id"
        """)]
    [InlineData("SqlServer", false, """
        SELECT [q].[Id], [q].[Title], [q].[IsDeleted], [q3].[Id], [q3].[DocId], [q3].[Id0], [q3].[Title], [q3].[IsDeleted]
        FROM [Docs] AS [q]
        OUTER APPLY (
            SELECT [q0].[Id], [q0].[DocId], [q2].[Id] AS [Id0], [q2].[Title], [q2].[IsDeleted]
            FROM [DocRefs] AS [q0]
            INNER JOIN (
                SELECT [q1].[Id], [q1].[Title], [q1].[IsDeleted]
                FROM [Docs] AS [q1]
                WHERE [q1].[IsDeleted] = CAST(0 AS bit)
            ) AS [q2] ON [q0].[DocId] = [q2].[Id]
            WHERE [q].[Id] = [q0].[DocId]
        ) AS [q3]
        WHERE [q].[IsDeleted] = CAST(0 AS bit)
        ORDER BY [q].[Id], [q3].[Id]
        """)]
    [InlineData("SqlServer", true, """
        SELECT [q].[Id], [q].[Title], [q].[IsDeleted]
        FROM [Docs] AS [q]
        WHERE [q].[IsDeleted] = CAST(0 AS bit)
        ORDER BY [q].[Id]

        SELECT [q].[Id], [q3].[Id], [q3].[DocId], [q3].[Id0], [q3].[Title], [q3].[IsDeleted]
        FROM [Docs] AS [q]
        CROSS APPLY (
            SELECT [q0].[Id], [q0].[DocId], [q2].[Id] AS [Id0], [q2].[Title], [q2].[IsDeleted]
            FROM [DocRefs] AS [q0]
            INNER JOIN (
                SELECT [q1].[Id], [q1].[Title], [q1].[IsDeleted]
                FROM [Docs] AS [q1]
                WHERE [q1].[IsDeleted] = CAST(0 AS bit)
            ) AS [q2] ON [q0].[DocId] = [q2].[Id]
            WHERE [q].[Id] = [q0].[DocId]
        ) AS [q3]
        WHERE [q].[IsDeleted] = CAST(0 AS bit)
        ORDER BY [q].[Id], [q3].[Id]
        """)]
    public void An_included_collection_reads_its_filtered_principal_from_the_join_that_filters_it(string provider, bool split, string expected)
    {
        using var db = QxuContext.Create(provider);
        var query = db.Docs.Include(d => d.Refs).ThenInclude(r => r.Doc);

        var sql = (split ? query.AsSplitQuery() : query).ToQueryString();

        Assert.Equal(expected.ReplaceLineEndings("\n"), sql);
    }

    [Theory]
    [InlineData("PostgreSql", false)]
    [InlineData("PostgreSql", true)]
    [InlineData("SqlServer", false)]
    [InlineData("SqlServer", true)]
    public void Paged_and_filtered_included_collections_join_the_filtered_principal_once(string provider, bool split)
    {
        using var db = QxuContext.Create(provider);
        var paged = db.Docs.Include(d => d.Refs.OrderBy(r => r.Id).Take(1)).ThenInclude(r => r.Doc);
        var filtered = db.Docs.Include(d => d.Refs.Where(r => r.Doc.Title != "x").OrderBy(r => r.Doc.Title)).ThenInclude(r => r.Doc);
        var nested = db.Docs.Include(d => d.Refs).ThenInclude(r => r.Doc).ThenInclude(d => d.Refs);

        // Each statement reads the root's own table and joins Docs once inside the collection (before: a third time
        // outside it); the elements' Doc is read from the collection's columns.
        var docs = provider == "SqlServer" ? "FROM [Docs]" : "FROM \"Docs\"";
        foreach (IQueryable<QxuDoc> query in new IQueryable<QxuDoc>[] { paged, filtered, nested })
        {
            var sql = (split ? query.AsSplitQuery() : query).ToQueryString();
            Assert.All(sql.Split("\n\n"), statement => Assert.InRange(Count(statement, docs), 0, 2));
            Assert.Contains(2, sql.Split("\n\n").Select(statement => Count(statement, docs)));
            Assert.Contains(provider == "SqlServer" ? "[Id] AS [Id0], " : "\"Id\" AS \"Id0\", ", sql);
        }
    }

    [Theory]
    [InlineData("PostgreSql", "SELECT \"q2\".\"Id\", \"q2\".\"DocId\", \"q2\".\"Id0\", \"q2\".\"Title\", \"q2\".\"IsDeleted\"\nFROM (\n    SELECT \"q\".\"Id\", \"q\".\"DocId\", \"q1\".\"Id\" AS \"Id0\", \"q1\".\"Title\", \"q1\".\"IsDeleted\"\n", "    LIMIT @__p_0\n) AS \"q2\"\nORDER BY \"q2\".\"Id\"")]
    [InlineData("SqlServer", "SELECT [q2].[Id], [q2].[DocId], [q2].[Id0], [q2].[Title], [q2].[IsDeleted]\nFROM (\n    SELECT TOP(@__p_0) [q].[Id], [q].[DocId], [q1].[Id] AS [Id0], [q1].[Title], [q1].[IsDeleted]\n", "    ORDER BY [q].[Id]\n) AS [q2]\nORDER BY [q2].[Id]")]
    public void A_paged_Include_reads_a_principal_joined_for_a_filter_from_the_page(string provider, string start, string end)
    {
        using var db = QxuContext.Create(provider);

        // The filter joins Doc before the page; Include reads it from the page's rows instead of joining it again after.
        var sql = db.DocRefs.Where(r => r.Doc.Title != "x").Include(r => r.Doc).OrderBy(r => r.Id).Take(2).ToQueryString();

        Assert.Contains(start, sql);
        Assert.EndsWith(end, sql);
        Assert.Equal(1, Count(sql, provider == "SqlServer" ? "FROM [Docs]" : "FROM \"Docs\""));
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
