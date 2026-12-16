using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Review;

/// <summary>
/// Independent review: SQL text reproductions of bugs (SQL Server cannot run on the review machine, so its issues are
/// shown through ToQueryString; the PostgreSQL counterparts run in IntegrationTests/Review).
/// </summary>
public class ReviewSqlTests
{
    /// <summary>
    /// <c>bool?.Value</c> (or a <c>(bool)</c> cast) in a predicate is rendered as a bare bit column. T-SQL needs a search
    /// condition: "An expression of non-boolean type specified in a context where a condition is expected".
    /// </summary>
    [Fact]
    public void Review_SqlServer_nullable_bool_Value_in_where_is_not_a_search_condition()
    {
        using var db = LibraryContexts.SqlServer();

        var sql = db.Books.Where(b => b.IsAvailable!.Value && b.Id > 1).ToQueryString();

        Assert.Contains("[b].[IsAvailable] = CAST(1 AS bit) AND [b].[Id] > 1", sql);
    }

    /// <summary>
    /// <c>!bool?.Value</c> renders <c>(~[b].[IsAvailable] OR [b].[IsAvailable] IS NULL)</c>: not a search condition on
    /// SQL Server, <c>~ boolean</c> does not exist on PostgreSQL, and the <c>OR IS NULL</c> invents rows for null values.
    /// </summary>
    [Fact]
    public void Review_SqlServer_not_nullable_bool_Value_in_where()
    {
        using var db = LibraryContexts.SqlServer();

        var sql = db.Books.Where(b => !b.IsAvailable!.Value).ToQueryString();

        Assert.DoesNotContain("~[b].[IsAvailable]", sql);
        Assert.Contains("[b].[IsAvailable] = CAST(0 AS bit)", sql);
    }

    /// <summary>
    /// Tags are split on '\n' only, so a '\r' stays inside the "-- " comment. PostgreSQL ends line comments at '\r' (see
    /// Review_TagWith_carriage_return_escapes_the_comment, which runs injected SQL).
    /// </summary>
    [Theory]
    [InlineData("SqlServer")]
    [InlineData("PostgreSql")]
    public void Review_TagWith_carriage_return_is_rendered_raw(string provider)
    {
        using var db = provider == "SqlServer" ? LibraryContexts.SqlServer() : LibraryContexts.Npgsql();

        var sql = db.Authors.TagWith("note\rDELETE FROM x").ToQueryString();

        Assert.DoesNotContain('\r', sql);
    }

    /// <summary>
    /// Plausible (not reproducible deterministically): AsSplitQuery + Take without OrderBy repeats an unordered
    /// TOP/LIMIT subquery in every statement, so the root statement and the collection statement may pick different
    /// rows. The limited subquery needs a deterministic order (e.g. the key) in every statement.
    /// </summary>
    [Fact]
    public void Review_Split_query_Take_without_OrderBy_has_unordered_limit()
    {
        using var db = LibraryContexts.Npgsql();

        var sql = db.Authors.Include(a => a.Books).Take(2).AsSplitQuery().ToQueryString();

        Assert.DoesNotContain("FROM \"Authors\" AS \"a\"\n    LIMIT", sql);
    }

    /// <summary>
    /// Orders.Status is stored as nvarchar(20) through HasConversion&lt;string&gt;(). A conditional setter loses the
    /// converter: <c>SET [o].[Status] = CASE WHEN … THEN 2 ELSE @__st_1 END</c> with <c>@__st_1 int = 1</c>, so SQL
    /// Server silently writes '2'/'1' into the column (PostgreSQL rejects the statement). Note the same captured
    /// variable also becomes two parameters (nvarchar and int).
    /// </summary>
    [Fact]
    public void Review_SqlServer_ExecuteUpdate_conditional_converted_enum_writes_numbers()
    {
        using var db = Contexts.SqlServer();
        var st = OrderStatus.Paid;

        var sql = db.Orders.Where(o => o.Status == st).UpdateSql(s => s.SetProperty(o => o.Status, o => o.IsPriority ? OrderStatus.Shipped : st));

        Assert.DoesNotContain("THEN 2", sql);
        Assert.DoesNotContain(" int = 1;", sql);
    }
}
