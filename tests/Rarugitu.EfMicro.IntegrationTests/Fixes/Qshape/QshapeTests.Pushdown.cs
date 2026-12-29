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

    [Fact]
    public async Task Value_of_an_optional_struct_keeps_its_type()
    {
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Opt != null).OrderBy(i => i.Id).Select(i => new { i.Id, V = i.Opt!.Value }).Take(5).Where(x => x.V.X > 2));
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Opt != null).OrderBy(i => i.Id).Select(i => i.Opt!.Value).Take(5).Where(v => v.X > 2));
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Opt != null && i.Id < 4).Select(i => i.Opt!.Value).Union(r.Items.Where(i => i.Opt != null).Select(i => i.Opt!.Value)));
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Opt != null).Select(i => new { i.G, V = i.Opt!.Value }).Distinct().OrderBy(x => x.V.X).Take(2));
        await AssertSameAsLinqAsync(r => r.Items.SelectMany(i => r.Items.Where(c => c.ParentId == i.Id && c.Opt != null).Select(c => c.Opt!.Value), (i, v) => new { i.Id, v }));
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new { i.Id, L = r.Items.Where(c => c.ParentId == i.Id && c.Opt != null).Select(c => c.Opt!.Value).ToList() }));
    }
}
