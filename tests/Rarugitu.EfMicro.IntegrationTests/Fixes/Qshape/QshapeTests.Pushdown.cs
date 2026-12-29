namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// What a projection keeps when an operator after it makes the query a derived table.
public abstract partial class QshapeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Distinct_collection_with_a_value_of_the_outer_row_can_be_paged(bool split)
    {
        await AssertSameAsLinqAsync(r => r.Items.OrderBy(i => i.Id).Select(i => new { i.Id, L = i.Parts.Select(p => new { p.Name, i.G }).Distinct().ToList() }).Take(2), split);
        await AssertSameAsLinqAsync(r => r.Items.OrderBy(i => i.Id).Select(i => new { i.Id, L = i.Parts.Select(p => new { p.Name, i.G }).Distinct().ToList() }).Skip(1), split);

        await using var db = Fixture.Create();
        var first = await Mode(db.QsItems.OrderBy(i => i.Id).Select(i => new { i.Id, L = i.Parts.Select(p => new { p.Name, i.G }).Distinct().ToList() }), split).FirstAsync(Ct);
        Assert.Equal(Describe(QsShapes.Items.Select(i => new { i.Id, L = i.Parts.Select(p => new { p.Name, i.G }).Distinct().ToList() }).First()), Describe(first));
    }
}
