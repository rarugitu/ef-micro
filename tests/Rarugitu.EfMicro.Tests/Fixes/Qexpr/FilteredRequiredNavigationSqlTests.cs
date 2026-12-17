namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>Q-8: a required navigation to a filtered entity joins the filtered derived table with INNER JOIN.</summary>
public sealed class FilteredRequiredNavigationSqlTests
{
    [Theory]
    [InlineData("PostgreSql", "FROM \"DocRefs\" AS \"q\"\nINNER JOIN (")]
    [InlineData("SqlServer", "FROM [DocRefs] AS [q]\nINNER JOIN (")]
    public void Required_navigation_to_a_filtered_entity_is_an_inner_join(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.DocRefs.Select(r => r.Doc.Title).ToQueryString();

        Assert.Contains(expected, sql);
        Assert.Contains("IsDeleted", sql);
        Assert.DoesNotContain("LEFT JOIN", sql);
    }
}
