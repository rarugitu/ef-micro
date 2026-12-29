namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// A missing element is null, and an element whose values are all NULL is not.
public abstract partial class QshapeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_element_with_a_collection_is_null(bool split)
    {
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new
        {
            i.Id,
            First = r.Items.Where(c => c.ParentId == i.Id).OrderBy(c => c.Id).Select(c => new { c.S, Items = c.Parts.Select(p => p.Id).ToList() }).FirstOrDefault(),
            Numbers = r.Items.Where(c => c.ParentId == i.Id).OrderBy(c => c.Id).Select(c => new { c.Id, c.H, Items = c.Parts.Select(p => p.Id).ToList() }).FirstOrDefault(),
            Named = i.Parts.OrderBy(p => p.Id).Select(p => new QsNamed { Name = p.Name, Items = p.Item.Parts.Select(x => x.Id).ToList() }).FirstOrDefault(),
        }), split);
        await AssertSameAsLinqAsync(r => r.Items.LeftJoin(
            r.Items.Select(c => new { c.ParentId, c.H, Items = c.Parts.Select(p => p.Id).ToList() }), i => i.Id, c => c.ParentId, (i, c) => new { i.Id, C = c }), split);
    }
}
