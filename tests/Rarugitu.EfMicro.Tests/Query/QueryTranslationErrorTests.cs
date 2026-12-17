using System.Linq.Expressions;
using Rarugitu.EfMicro.Query;

namespace Rarugitu.EfMicro.Tests.Queries;

/// <summary>Queries rejected with a clear error instead of SQL that would return wrong rows, and literal rules.</summary>
public sealed class QueryTranslationErrorTests
{
    public static TheoryData<string> Providers => ["PostgreSql", "SqlServer"];

    private static LibraryContext Create(string provider) => provider == "SqlServer" ? LibraryContexts.SqlServer() : LibraryContexts.Npgsql();

    [Theory]
    [MemberData(nameof(Providers))]
    [Trait("Requirement", "QRY-8")]
    [Trait("Requirement", "VAL-5")]
    public void Ordering_comparisons_of_enums_stored_as_text_are_rejected(string provider)
    {
        using var db = Create(provider);

        var error = Assert.Throws<InvalidOperationException>(() => db.Events.Where(e => e.Kind > EventKind.Talk).ToQueryString());

        Assert.Contains("stored as text", error.Message);
        Assert.Contains("Contains", error.Message);
        Assert.Contains(".Kind", error.Message);
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void Infinite_constants_are_typed_literals_on_PostgreSql()
    {
        using var db = LibraryContexts.Npgsql();

        var sql = db.Authors.Where(a => a.Rating < double.PositiveInfinity && a.Rating > double.NegativeInfinity).Select(a => a.Id).ToQueryString();

        Assert.EndsWith(
            "WHERE \"a\".\"Rating\" < CAST('Infinity' AS double precision) AND \"a\".\"Rating\" > CAST('-Infinity' AS double precision)",
            sql);
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void Non_finite_constants_are_rejected_on_SqlServer()
    {
        using var db = LibraryContexts.SqlServer();

        var error = Assert.Throws<InvalidOperationException>(() => db.Authors.Where(a => a.Rating < double.PositiveInfinity).ToQueryString());

        Assert.Contains("cannot hold Infinity", error.Message);
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public void PostgreSql_DateTime_literals_follow_the_parameter_rules()
    {
        using var db = LibraryContexts.Npgsql();
        var local = new DateTime(2020, 6, 1, 12, 0, 0, DateTimeKind.Local);
        var utc = local.ToUniversalTime();

        // Constant nodes: their values are sent as parameters (S-5), with the same Kind rules.
        var b = Expression.Parameter(typeof(Book), "b");
        Expression<Func<Book, bool>> After(DateTime value)
            => Expression.Lambda<Func<Book, bool>>(Expression.GreaterThan(Expression.Property(b, nameof(Book.PublishedAt)), Expression.Constant(value)), b);

        var sql = db.Books.Where(After(local)).Select(x => x.Id).ToQueryString();
        var error = Assert.Throws<InvalidOperationException>(() => db.Books.Where(After(new DateTime(2020, 6, 1))).Select(x => x.Id).ToQueryString());

        Assert.Contains($"-- @__0='{utc:yyyy-MM-ddTHH:mm:ss}Z'", sql);
        Assert.EndsWith("\"b\".\"PublishedAt\" > @__0", sql);
        Assert.Contains("Kind=Unspecified", error.Message);
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public void Plan_caches_are_bounded()
    {
        var cache = new PlanCache<object>();
        var compiled = 0;
        object Compile(Expression _)
        {
            compiled++;
            return new object();
        }

        for (var i = 0; i < PlanCache<object>.MaxEntries; i++)
        {
            _ = cache.GetOrAdd(Expression.Constant(i), Compile);
        }

        // A-2: past the bound the least recently used plans make room (they used to stop caching): 0 was used again, so
        // the next unused one (1) is evicted for the new plan, which stays cached.
        _ = cache.GetOrAdd(Expression.Constant(0), Compile);
        _ = cache.GetOrAdd(Expression.Constant(PlanCache<object>.MaxEntries), Compile);
        _ = cache.GetOrAdd(Expression.Constant(PlanCache<object>.MaxEntries), Compile);
        _ = cache.GetOrAdd(Expression.Constant(0), Compile);
        Assert.Equal(PlanCache<object>.MaxEntries + 1, compiled);

        _ = cache.GetOrAdd(Expression.Constant(1), Compile);
        Assert.Equal(PlanCache<object>.MaxEntries + 2, compiled);
        Assert.Equal(PlanCache<object>.MaxEntries, cache.Count);
    }
}
