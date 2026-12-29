namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// The element of a union can be missing when it can be missing on either side.
public abstract partial class QshapeTests
{
    [Fact]
    public async Task Optional_navigation_on_either_side_of_a_union_can_be_null()
    {
        await using var db = Fixture.Create();
        int?[] all = [.. QsShapes.Items.Select(i => i.ParentId), 4];

        Assert.Equal(all.Order(), (await db.QsItems.Where(i => i.Id == 4).Concat(db.QsItems.Select(i => i.Parent!)).ToListAsync(Ct)).Select(i => i?.Id).Order());
        Assert.Equal(all.Order(), (await db.QsItems.Select(i => i.Parent!).Concat(db.QsItems.Where(i => i.Id == 4)).ToListAsync(Ct)).Select(i => i?.Id).Order());
        Assert.Equal(all.Distinct().Order(), (await db.QsItems.Where(i => i.Id == 4).Union(db.QsItems.Select(i => i.Parent!)).ToListAsync(Ct)).Select(i => i?.Id).Order());

        var nested = await db.QsItems.Where(i => i.Id == 4).Select(i => new { i.Id, P = i }).Concat(db.QsItems.Select(i => new { i.Id, P = i.Parent! })).ToListAsync(Ct);
        Assert.Equal(all.Order(), nested.Select(x => x.P?.Id).Order());
    }

    [Fact]
    public Task Optional_struct_on_the_right_side_of_a_union_can_be_null()
        => AssertSameAsLinqAsync(r => r.Items.Where(i => i.Opt != null).Select(i => i.Opt).Concat(r.Items.Select(i => i.Opt)));
}
