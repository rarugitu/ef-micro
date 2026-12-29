namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// ToList().Count and ToArray().Length count the rows of the query, after its paging, Distinct and grouping.
public abstract partial class QshapeTests
{
    [Fact]
    public Task Collection_count_in_a_projection_counts_the_result_rows()
        => AssertSameAsLinqAsync(r => r.Items.Select(i => new
        {
            i.Id,
            Plain = i.Parts.ToList().Count,
            Take = i.Parts.OrderBy(p => p.Id).Take(1).ToList().Count,
            Skip = i.Parts.OrderBy(p => p.Id).Skip(1).ToArray().Length,
            Page = r.Parts.Where(p => p.ItemId == i.Id).OrderBy(p => p.Id).Skip(1).Take(1).ToList().Count,
            Distinct = i.Parts.Select(p => p.Name).Distinct().ToList().Count,
            DistinctLength = i.Parts.Select(p => p.M).Distinct().ToArray().Length,
            Groups = i.Parts.GroupBy(p => p.M).Select(g => g.Key).ToList().Count,
            GroupsLength = i.Parts.GroupBy(p => p.C).Select(g => new { g.Key, N = g.Count() }).ToArray().Length,
        }));

    [Fact]
    public async Task Collection_count_in_a_condition_counts_the_result_rows()
    {
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Parts.OrderBy(p => p.Id).Take(1).ToList().Count > 1).Select(i => i.Id));
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Parts.OrderBy(p => p.Id).Skip(1).ToArray().Length == 0).Select(i => i.Id));
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Parts.Select(p => p.M).Distinct().ToList().Count == 1).Select(i => i.Id));
        await AssertSameAsLinqAsync(r => r.Items.Where(i => i.Parts.GroupBy(p => p.M).Select(g => g.Key).ToArray().Length == 2).Select(i => i.Id));
    }

    [Fact]
    public async Task ExecuteDelete_by_a_paged_collection_count_deletes_only_the_matching_rows()
    {
        await using var db = Fixture.Create();
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);

        Assert.Equal(0, await db.QsItems.Where(i => i.Parts.OrderBy(p => p.Id).Take(1).ToList().Count > 1).ExecuteDeleteAsync(Ct));
        Assert.Equal(1, await db.QsItems.Where(i => i.Parts.Select(p => p.M).Distinct().ToArray().Length > 1).ExecuteDeleteAsync(Ct));

        Assert.Equal([2, 3, 4, 5], (await db.QsItems.Select(i => i.Id).ToListAsync(Ct)).Order());
    }
}
