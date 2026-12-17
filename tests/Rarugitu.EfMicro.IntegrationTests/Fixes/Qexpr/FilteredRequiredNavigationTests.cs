namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>
/// Q-8: a required navigation to an entity with a query filter is an INNER JOIN (PRD REL-2, EF Core): a dependent whose
/// principal is filtered out is filtered out too, it never shows a null required navigation.
/// </summary>
public abstract class FilteredRequiredNavigationTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    private static IEnumerable<QxDocRef> VisibleRefs
        => QexprSeed.DocRefs.Where(r => QexprSeed.Docs.Single(d => d.Id == r.DocId) is { IsDeleted: false });

    private static string TitleOf(QxDocRef r) => QexprSeed.Docs.Single(d => d.Id == r.DocId).Title;

    [Fact]
    public async Task Projections_filters_and_counts_skip_dependents_of_filtered_principals()
    {
        await using var db = Db();

        var titles = await db.DocRefs.OrderBy(r => r.Id).Select(r => new { r.Id, r.Doc.Title }).ToListAsync(Ct);
        var notA = await db.DocRefs.Where(r => r.Doc.Title != "a").OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(Ct);
        var count = await db.DocRefs.CountAsync(r => r.Doc.Title.Length > 0, Ct);

        Assert.Equal(VisibleRefs.OrderBy(r => r.Id).Select(r => new { r.Id, Title = TitleOf(r) }).ToList(), titles);
        Assert.Equal(VisibleRefs.Where(r => TitleOf(r) != "a").Select(r => r.Id).ToList(), notA);
        Assert.Equal(VisibleRefs.Count(), count);
    }

    [Fact]
    public async Task Include_never_returns_a_null_required_navigation()
    {
        await using var db = Db();

        var refs = await db.DocRefs.Include(r => r.Doc).OrderBy(r => r.Id).ToListAsync(Ct);
        var all = await db.DocRefs.IgnoreQueryFilters().Include(r => r.Doc).OrderBy(r => r.Id).ToListAsync(Ct);

        Assert.Equal(VisibleRefs.Select(r => r.Id), refs.Select(r => r.Id));
        Assert.All(refs, r => Assert.Equal(TitleOf(r), r.Doc.Title));
        Assert.Equal(QexprSeed.DocRefs.Select(r => r.Id), all.Select(r => r.Id));
        Assert.All(all, r => Assert.NotNull(r.Doc));
    }
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class FilteredRequiredNavigationTests_PostgreSql(QexprPostgreSqlFixture fixture) : FilteredRequiredNavigationTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class FilteredRequiredNavigationTests_SqlServer(QexprSqlServerFixture fixture) : FilteredRequiredNavigationTests(fixture);
