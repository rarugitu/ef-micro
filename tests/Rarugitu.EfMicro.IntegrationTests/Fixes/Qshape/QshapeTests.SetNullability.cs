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

    [Fact]
    public async Task A_NULL_column_of_a_distinct_or_paged_query_has_the_type_of_the_value()
    {
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new { i.Id, V = (int?)null }).Distinct().Concat(r.Items.Select(i => new { i.Id, V = i.N })));
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new { i.Id, V = i.N }).Union(r.Items.Select(i => new { i.Id, V = (int?)null }).Distinct()));
        await AssertSameAsLinqAsync(r => r.Items.OrderBy(i => i.Id).Select(i => new { i.Id, V = (int?)null }).Take(2).Concat(r.Items.Select(i => new { i.Id, V = i.N })));
        await AssertSameAsLinqAsync(r => r.Items.OrderBy(i => i.Id).Select(i => new { i.Id, V = (int?)null }).Take(2).Where(x => x.V != 1));
        await AssertSameAsLinqAsync(r => r.Items.OrderBy(i => i.Id).Select(i => new { i.G, V = (int?)null }).Take(3).GroupBy(x => x.G).Select(g => new { g.Key, S = g.Sum(x => x.V), M = g.Max(x => x.V) }));
    }
}
