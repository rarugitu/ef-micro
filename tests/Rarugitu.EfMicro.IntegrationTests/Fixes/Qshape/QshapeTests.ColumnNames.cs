namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// Names the translator adds to a derived table differ from its other columns also when case is ignored (SQL Server).
public abstract partial class QshapeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generated_column_names_do_not_clash_with_columns_that_differ_in_case(bool split)
    {
        await AssertSameAsLinqAsync(r => r.Parts.GroupBy(p => 1).Select(g => new { g.Key, N = g.Count(), S = g.Sum(p => p.C) }), split);
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new { i.Id, L = i.Parts.Select(p => new { p.M, p.Name }).Distinct().ToList() }), split);
        await AssertSameAsLinqAsync(r => r.Items.SelectMany(i => r.Parts.Where(p => p.ItemId == i.Id).Select(p => new { p.M, p.Name }).DefaultIfEmpty(), (i, p) => new { i.Id, p }), split);
        await AssertSameAsLinqAsync(r => r.Items.OrderBy(i => i.Id).Select(i => new { i.Id, id = i.G + 1 }).Take(3).Where(x => x.id > 1), split);
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new { i.Id, id = i.G + 1 }).Union(r.Items.Select(i => new { i.Id, id = i.G + 2 })), split);
    }
}
