namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>
/// Q-8 (independent review): an included collection's required reference to a filtered entity is joined once, inside
/// the collection's query, where its INNER JOIN drops the elements whose principal is filtered out; the included values
/// are read from that join. The results are those of the earlier double join: LINQ to Objects over the seed, with the
/// collection's page taken before hidden principals are dropped (b385b4d), unless a filter or ordering of the
/// collection itself reads the principal (then, as in EF Core, it is joined before the page).
/// </summary>
public abstract class FilteredPrincipalJoinTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    private static bool Visible(QxDocRef r) => !DocOf(r).IsDeleted;

    private static QxDoc DocOf(QxDocRef r) => QexprSeed.Docs.Single(d => d.Id == r.DocId);

    private static IEnumerable<QxDocRef> RefsOf(QxNum n) => QexprSeed.DocRefs.Where(r => r.NumId == n.Id).OrderBy(r => r.Id);

    private string DocsTable => Fixture.IsSqlServer ? "FROM [QxDocs]" : "FROM \"QxDocs\"";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Included_collections_read_the_filtered_principal_from_their_own_join(bool split)
    {
        await using var db = Db();
        var all = db.Nums.OrderBy(n => n.Id).Include(n => n.Refs).ThenInclude(r => r.Doc);
        var paged = db.Nums.OrderBy(n => n.Id).Include(n => n.Refs.OrderByDescending(r => r.Id).Take(1)).ThenInclude(r => r.Doc);
        var filtered = db.Nums.OrderBy(n => n.Id).Include(n => n.Refs.Where(r => r.Doc.Title != "c")).ThenInclude(r => r.Doc);
        var ordered = db.Nums.OrderBy(n => n.Id).Include(n => n.Refs.OrderByDescending(r => r.Doc.Title).Take(1)).ThenInclude(r => r.Doc);
        var rootPaged = db.Nums.OrderBy(n => n.Id).Skip(1).Take(2).Include(n => n.Refs).ThenInclude(r => r.Doc);

        await AssertLoads(all, nums => nums.Select(n => (n, RefsOf(n).Where(Visible))));
        await AssertLoads(paged, nums => nums.Select(n => (n, RefsOf(n).OrderByDescending(r => r.Id).Take(1).Where(Visible))));
        await AssertLoads(filtered, nums => nums.Select(n => (n, RefsOf(n).Where(Visible).Where(r => DocOf(r).Title != "c"))));
        await AssertLoads(ordered, nums => nums.Select(n => (n, RefsOf(n).Where(Visible).OrderByDescending(r => DocOf(r).Title).Take(1))));
        await AssertLoads(rootPaged, nums => nums.Skip(1).Take(2).Select(n => (n, RefsOf(n).Where(Visible))));

        async Task AssertLoads(IQueryable<QxNum> query, Func<IEnumerable<QxNum>, IEnumerable<(QxNum Num, IEnumerable<QxDocRef> Refs)>> expected)
        {
            query = split ? query.AsSplitQuery() : query;
            var actual = await query.ToListAsync(Ct);

            Assert.Equal(
                expected(QexprSeed.Nums.OrderBy(n => n.Id)).Select(e => e.Num.Id + ":" + string.Join(",", e.Refs.Select(r => r.Id + DocOf(r).Title).Order())),
                actual.Select(n => n.Id + ":" + string.Join(",", n.Refs.Select(r => r.Id + r.Doc.Title).Order())));

            // QxDocs once per statement: the join inside the collection, no second join to read the values.
            Assert.All(query.ToQueryString().Split("\n\n"), statement => Assert.InRange(Count(statement, DocsTable), 0, 1));
        }
    }

    [Fact]
    public async Task A_paged_Include_reads_a_principal_its_filter_joined_from_the_page()
    {
        await using var db = Db();
        var query = db.DocRefs.Where(r => r.Doc.Title != "x").Include(r => r.Doc).OrderBy(r => r.Id).Skip(1).Take(2);

        var actual = await query.ToListAsync(Ct);

        var expected = QexprSeed.DocRefs.Where(Visible).OrderBy(r => r.Id).Skip(1).Take(2).Select(r => r.Id + DocOf(r).Title);
        Assert.Equal(expected, actual.Select(r => r.Id + r.Doc.Title));
        Assert.Equal(1, Count(query.ToQueryString(), DocsTable));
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

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class FilteredPrincipalJoinTests_PostgreSql(QexprPostgreSqlFixture fixture) : FilteredPrincipalJoinTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class FilteredPrincipalJoinTests_SqlServer(QexprSqlServerFixture fixture) : FilteredPrincipalJoinTests(fixture);
