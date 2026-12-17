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
}
