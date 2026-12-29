namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// A single element looked up for the rows of a nested query, over a navigation of the outer row.
public abstract partial class QshapeTests
{
    [Fact]
    public async Task Element_that_depends_on_the_inner_row_is_joined_to_the_inner_query()
    {
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Parts.Any(c => i.Parts.OrderBy(x => x.Id).First(x => x.Q <= c.Q).Id > 1)).Select(i => i.Id));
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Parts.Select(p => new { V = p.Q }).Any(c => i.Parts.OrderBy(x => x.Id).First(x => x.Q <= c.V).Id > 1)).Select(i => i.Id));
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Parts.All(c => i.Parts.OrderBy(x => x.Id).First(x => x.Q <= c.Q).Id > 1)).Select(i => i.Id));
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new { i.Id, L = i.Parts.Select(c => i.Parts.OrderByDescending(x => x.Id).First(x => x.Q <= c.Q).Name).ToList() }));
    }
}
