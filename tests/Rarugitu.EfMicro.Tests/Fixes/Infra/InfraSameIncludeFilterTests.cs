using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Infra;

/// <summary>
/// REL-6: a filtered Include repeated with the same filter, to add another <c>ThenInclude</c>, is the same Include, also when
/// the filter uses captured values.
/// </summary>
public sealed class InfraSameIncludeFilterTests
{
    [Fact]
    public void A_filter_with_captured_values_can_be_repeated()
    {
        using var db = LibraryContexts.Npgsql();
        var min = 5m;
        var title = "x";
        var start = new DateTime(2024, 1, 8);

        var once = db.Authors.Include(a => a.Books.Where(b => b.Price > min && b.Title != title)).ThenInclude(b => b.Reviews).ToQueryString();
        var repeated = db.Authors
            .Include(a => a.Books.Where(b => b.Price > min && b.Title != title)).ThenInclude(b => b.Reviews)
            .Include(a => a.Books.Where(b => b.Price > min && b.Title != title)).ToQueryString();
        var both = db.Authors
            .Include(a => a.Books.Where(b => b.Price > min + 1)).ThenInclude(b => b.Reviews)
            .Include(a => a.Books.Where(b => b.Price > min + 1)).ThenInclude(b => b.Author)
            .Where(a => a.Name != title)
            .ToQueryString();
        var called = db.Authors
            .Include(a => a.Books.Where(b => b.Price > start.AddDays(-7).Day)).ThenInclude(b => b.Reviews)
            .Include(a => a.Books.Where(b => b.Price > start.AddDays(-7).Day)).ToQueryString();

        Assert.Equal(once, repeated);
        Assert.Contains("\"Reviews\"", both, StringComparison.Ordinal);
        Assert.Contains("\"Reviews\"", called, StringComparison.Ordinal);
    }

    [Fact]
    public void Both_sides_of_a_union_can_have_it()
    {
        using var db = LibraryContexts.Npgsql();
        var min = 5m;

        var sql = db.Authors.Where(a => a.Id < 3).Include(a => a.Books.Where(b => b.Price > min))
            .Union(db.Authors.Where(a => a.Id > 5).Include(a => a.Books.Where(b => b.Price > min))).ToQueryString();

        Assert.Contains("\"Books\"", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Different_values_stay_different_filters()
    {
        using var db = LibraryContexts.Npgsql();
        var min = 5m;
        var other = 5m;

        var error = Assert.Throws<InvalidOperationException>(() => db.Authors
            .Include(a => a.Books.Where(b => b.Price > min)).ThenInclude(b => b.Reviews)
            .Include(a => a.Books.Where(b => b.Price > other)).ToQueryString());

        Assert.Contains("is included with different filters", error.Message, StringComparison.Ordinal);
    }
}
