namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>
/// Q-8 with paging: a required navigation to a filtered entity is an INNER JOIN applied to the query's result rows, so
/// after Skip/Take, DISTINCT or a set operation the page is taken first and rows whose principal is filtered out are
/// then dropped (EF Core). Expected values: LINQ to Objects over the seed, page first, then the visible rows.
/// </summary>
public abstract class FilteredNavigationPagingTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    private static bool Visible(QxDocRef r) => !QexprSeed.Docs.Single(d => d.Id == r.DocId).IsDeleted;

    private static QxDoc DocOf(QxDocRef r) => QexprSeed.Docs.Single(d => d.Id == r.DocId);

    private static IEnumerable<QxDocRef> Refs => QexprSeed.DocRefs.OrderBy(r => r.Id);

    [Fact]
    public async Task Take_then_a_navigation_drops_hidden_rows_from_the_page()
    {
        await using var db = Db();

        var taken = await db.DocRefs.OrderBy(r => r.Id).Take(2).Select(r => new { r.Id, r.Doc.Title }).ToListAsync(Ct);
        var skipped = await db.DocRefs.OrderBy(r => r.Id).Skip(1).Take(1).Select(r => new { r.Id, r.Doc.Title }).ToListAsync(Ct);
        var filtered = await db.DocRefs.OrderBy(r => r.Id).Take(2).Where(r => r.Id > 0).Select(r => new { r.Id, r.Doc.Title }).ToListAsync(Ct);

        Assert.Equal(Refs.Take(2).Where(Visible).Select(r => new { r.Id, DocOf(r).Title }).ToList(), taken);
        Assert.Equal(Refs.Skip(1).Take(1).Where(Visible).Select(r => new { r.Id, DocOf(r).Title }).ToList(), skipped);
        Assert.Equal(taken, filtered);
        Assert.Equal([1], taken.Select(t => t.Id));
    }

    [Fact]
    public async Task Take_then_Include_drops_hidden_rows_from_the_page()
    {
        await using var db = Db();

        var included = await db.DocRefs.OrderBy(r => r.Id).Take(2).Include(r => r.Doc).ToListAsync(Ct);
        var includedFirst = await db.DocRefs.Include(r => r.Doc).OrderBy(r => r.Id).Skip(1).Take(2).ToListAsync(Ct);

        Assert.Equal(Refs.Take(2).Where(Visible).Select(r => r.Id), included.Select(r => r.Id));
        Assert.All(included, r => Assert.Equal(DocOf(r).Title, r.Doc.Title));
        Assert.Equal(Refs.Skip(1).Take(2).Where(Visible).Select(r => r.Id), includedFirst.Select(r => r.Id));
    }

    [Fact]
    public async Task Aggregates_distinct_and_set_operations_join_after_their_rows()
    {
        await using var db = Db();

        var sum = await db.DocRefs.OrderBy(r => r.Id).Take(3).SumAsync(r => r.Doc.Id, Ct);
        var distinct = await db.DocRefs.Distinct().Select(r => r.Doc.Title).OrderBy(t => t).ToListAsync(Ct);
        var concat = await db.DocRefs.Where(r => r.Id <= 2).Concat(db.DocRefs.Where(r => r.Id > 2)).Select(r => new { r.Id, r.Doc.Title }).OrderBy(r => r.Id).ToListAsync(Ct);

        Assert.Equal(Refs.Take(3).Where(Visible).Sum(r => DocOf(r).Id), sum);
        Assert.Equal(Refs.Where(Visible).Select(r => DocOf(r).Title).Order().ToList(), distinct);
        Assert.Equal(Refs.Where(Visible).Select(r => new { r.Id, DocOf(r).Title }).ToList(), concat);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_paged_collection_projection_joins_after_its_page(bool split)
    {
        await using var db = Db();

        var query = db.Docs.OrderBy(d => d.Id)
            .Select(d => new { d.Id, Titles = db.DocRefs.Where(r => r.DocId >= d.Id).OrderBy(r => r.Id).Take(2).Select(r => r.Doc.Title).ToList() });
        var actual = await (split ? query.AsSplitQuery() : query).ToListAsync(Ct);

        var expected = QexprSeed.Docs.Where(d => !d.IsDeleted).OrderBy(d => d.Id)
            .Select(d => new { d.Id, Titles = Refs.Where(r => r.DocId >= d.Id).Take(2).Where(Visible).Select(r => DocOf(r).Title).ToList() })
            .ToList();
        Assert.Equal(expected.Select(e => (e.Id, string.Join(",", e.Titles))), actual.Select(a => (a.Id, string.Join(",", a.Titles))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Included_collection_elements_with_a_hidden_principal_are_dropped_in_single_and_split_queries(bool split)
    {
        await using var db = Db();

        var all = db.Nums.OrderBy(n => n.Id).Include(n => n.Refs).ThenInclude(r => r.Doc);
        var paged = db.Nums.OrderBy(n => n.Id).Include(n => n.Refs.OrderByDescending(r => r.Id).Take(1)).ThenInclude(r => r.Doc);
        var allNums = await (split ? all.AsSplitQuery() : all).ToListAsync(Ct);
        var pagedNums = await (split ? paged.AsSplitQuery() : paged).ToListAsync(Ct);

        string Expected(Func<IEnumerable<QxDocRef>, IEnumerable<QxDocRef>> page)
            => string.Join(" ", QexprSeed.Nums.OrderBy(n => n.Id).Select(n => n.Id + ":" + string.Join(",", page(Refs.Where(r => r.NumId == n.Id)).Where(Visible).Select(r => r.Id))));
        string Actual(List<QxNum> nums)
            => string.Join(" ", nums.Select(n => n.Id + ":" + string.Join(",", n.Refs.OrderBy(r => r.Id).Select(r => r.Id))));

        Assert.Equal(Expected(refs => refs), Actual(allNums));
        Assert.Equal(Expected(refs => refs.OrderByDescending(r => r.Id).Take(1)), Actual(pagedNums));
        Assert.All(allNums.SelectMany(n => n.Refs).Concat(pagedNums.SelectMany(n => n.Refs)), r => Assert.Equal(DocOf(r).Title, r.Doc.Title));
    }
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class FilteredNavigationPagingTests_PostgreSql(QexprPostgreSqlFixture fixture) : FilteredNavigationPagingTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class FilteredNavigationPagingTests_SqlServer(QexprSqlServerFixture fixture) : FilteredNavigationPagingTests(fixture);
