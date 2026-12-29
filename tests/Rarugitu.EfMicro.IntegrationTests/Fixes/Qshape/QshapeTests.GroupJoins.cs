namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// GroupJoin's result selector reads the outer query's result rows, as Select's does.
public abstract partial class QshapeTests
{
    [Fact]
    public async Task GroupJoin_after_Distinct_keeps_the_distinct_rows()
    {
        await AssertSameAsLinqAsync(r => r.Items.Select(i => i.G).Distinct().GroupJoin(r.Parts, g => g, p => p.ItemId, (g, parts) => new { Any = parts.Count() >= 1 }));
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.G).Select(g => new { g.Key, N = g.Count() })
            .GroupJoin(r.Parts, g => g.Key, p => p.ItemId, (g, parts) => new { g.Key, V = parts.Count(p => p.Q == g.N) }));
    }

    [Fact]
    public async Task GroupJoin_after_Take_reads_a_filtered_required_navigation_of_the_page()
    {
        await using var db = Fixture.Create();
        var actual = await db.QsPages.OrderBy(p => p.Id).Take(2)
            .GroupJoin(db.QsParts, p => p.Id, x => x.ItemId, (p, parts) => new { p.Id, p.Doc.Title, N = parts.Count() })
            .ToListAsync(Ct);

        // The document of page 2 is hidden, so its row is dropped (as with Select); page 3 is not on the page.
        AssertSameRows([new { Id = 1, Title = "one", N = 3 }], actual);
    }
}
