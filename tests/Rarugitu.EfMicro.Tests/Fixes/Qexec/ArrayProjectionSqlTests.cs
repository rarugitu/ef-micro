namespace Rarugitu.EfMicro.Tests.Fixes.Qexec;

/// <summary>Q-14: ToArray() in a collection projection loads the collection like ToList(); only the client shaping differs.</summary>
public sealed class ArrayProjectionSqlTests
{
    [Theory]
    [InlineData("PostgreSql", false)]
    [InlineData("PostgreSql", true)]
    [InlineData("SqlServer", false)]
    [InlineData("SqlServer", true)]
    public void ToArray_has_the_sql_of_ToList(string provider, bool split)
    {
        using var db = provider == "SqlServer" ? Contexts.SqlServer() : Contexts.Npgsql();
        var arrays = db.Customers.Select(c => new { c.Id, Ids = c.Orders.Where(o => o.Total > 1).OrderBy(o => o.Id).Select(o => o.Id).ToArray(), Orders = c.Orders.ToArray() });
        var lists = db.Customers.Select(c => new { c.Id, Ids = c.Orders.Where(o => o.Total > 1).OrderBy(o => o.Id).Select(o => o.Id).ToList(), Orders = c.Orders.ToList() });

        Assert.Equal((split ? lists.AsSplitQuery() : lists).ToQueryString(), (split ? arrays.AsSplitQuery() : arrays).ToQueryString());
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Arrays_in_constructors_records_and_nested_collections_translate(string provider)
    {
        using var db = provider == "SqlServer" ? Contexts.SqlServer() : Contexts.Npgsql();

        Assert.Contains("ORDER BY", db.Customers.Select(c => new Holder(c.Id, c.Orders.Select(o => o.Total).ToArray())).ToQueryString());
        Assert.Contains("ORDER BY", db.Customers.Select(c => c.Orders.Select(o => new { o.Id, Ids = db.Orders.Where(x => x.CustomerId == o.CustomerId).Select(x => x.Id).ToArray() }).ToArray()).ToQueryString());
    }

    private sealed record Holder(int Id, decimal[] Totals);
}
