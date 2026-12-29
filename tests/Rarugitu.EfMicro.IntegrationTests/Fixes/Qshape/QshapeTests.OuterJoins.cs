namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// LeftJoin and RightJoin over plain and computed elements: a missing element is the default of its type.
public abstract partial class QshapeTests
{
    [Fact]
    public async Task LeftJoin_gives_the_default_of_a_missing_number()
    {
        await AssertSameAsLinqAsync(r => r.Items.LeftJoin(r.Parts.Select(p => p.ItemId), i => i.Id, id => id, (i, id) => new { i.Id, id }));
        await AssertSameAsLinqAsync(r => r.Items.LeftJoin(r.Parts.Select(p => p.ItemId), i => i.Id, id => id, (i, id) => new { i.Id, id }).Where(x => x.id == 0));
        await AssertSameAsLinqAsync(r => r.Items.LeftJoin(r.Parts.Select(p => p.Q + 1), i => i.Id, q => q, (i, q) => new { i.Id, V = q + 1 }));
        await AssertSameAsLinqAsync(r => r.Items.LeftJoin(r.Parts.Select(p => p.Name), i => i.S, n => n, (i, n) => new { i.Id, n }));
    }

    [Fact]
    public async Task RightJoin_gives_the_default_of_a_missing_element()
    {
        await AssertSameAsLinqAsync(r => r.Parts.Select(p => p.ItemId).RightJoin(r.Items, id => id, i => i.Id, (id, i) => new { id, i.Id }));
        await AssertSameAsLinqAsync(r => r.Parts.Select(p => p.ItemId).RightJoin(r.Items, id => id, i => i.Id, (id, i) => new { id, i.Id }).Where(x => x.id == 0));
        await AssertSameAsLinqAsync(r => r.Items.Select(i => i.S ?? "none").RightJoin(r.Parts, s => s, p => p.Name, (s, p) => new { s, p.Id }));
        await AssertSameAsLinqAsync(r => r.Parts.Select(p => new { p.ItemId, V = p.Name ?? "none" }).RightJoin(r.Items, x => x.ItemId, i => i.Id, (x, i) => new { x, i.Id }));
        await AssertSameAsLinqAsync(r => r.Parts.Select(p => new { p.ItemId, V = p.Name ?? "none" }).RightJoin(r.Items, x => x.ItemId, i => i.Id, (x, i) => new { Missing = x == null, i.Id }));
    }
}
