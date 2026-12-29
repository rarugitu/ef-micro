namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// A write over a paged join names the columns of the table it changes, not those of the derived table: QsTwin has real
// columns with the names (Id0, Name0) the derived table gives its Id and Name.
public abstract partial class QshapeTests
{
    [Fact]
    public async Task ExecuteDelete_over_a_paged_join_deletes_the_selected_row()
    {
        await using var db = Fixture.Create();
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);

        var deleted = await db.QsCustomers.Join(db.QsTwins, c => c.Id, t => t.Id, (c, t) => new { c, t })
            .OrderBy(x => x.t.Id).Take(2).Where(x => x.t.Id < 2).Select(x => x.t).ExecuteDeleteAsync(Ct);

        Assert.Equal(1, deleted);
        Assert.Equal([2, 3], (await db.QsTwins.Select(t => t.Id).ToListAsync(Ct)).Order());
    }

    [Fact]
    public async Task ExecuteUpdate_over_a_paged_join_updates_the_selected_row()
    {
        await using var db = Fixture.Create();
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);

        var updated = await db.QsCustomers.Join(db.QsTwins, c => c.Id, t => t.Id, (c, t) => new { c, t })
            .OrderBy(x => x.t.Id).Take(2).Where(x => x.t.Id < 2).Select(x => x.t).ExecuteUpdateAsync(s => s.SetProperty(t => t.Name, t => t.Name + "!"), Ct);

        Assert.Equal(1, updated);
        AssertSameRows(
            [new { Id = 1, Name = "one!", Name0 = "-" }, new { Id = 2, Name = "two", Name0 = "-" }, new { Id = 3, Name = "three", Name0 = "-" }],
            await db.QsTwins.Select(t => new { t.Id, t.Name, t.Name0 }).ToListAsync(Ct));
    }

    [Fact]
    public async Task Writes_over_a_paged_join_work_for_other_tables_and_composite_keys()
    {
        await using var db = Fixture.Create();
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);

        // Rows 1 (order 1) and 2 (order 2) are on the page.
        Assert.Equal(2, await db.QsCustomers.Join(db.QsOrders, c => c.Id, o => o.CustomerId, (c, o) => new { c, o })
            .OrderBy(x => x.o.Id).Take(2).Select(x => x.o).ExecuteUpdateAsync(s => s.SetProperty(o => o.Total, o => o.Total + 1), Ct));
        Assert.Equal([1, 2], (await db.QsOrders.Where(o => o.Total == 11 || o.Total == 21).Select(o => o.Id).ToListAsync(Ct)).Order());

        Assert.Equal(1, await db.QsCustomers.Join(db.QsPairs, c => c.Id, p => p.Id, (c, p) => new { c, p })
            .OrderBy(x => x.p.Value).Take(3).Where(x => x.p.Value > 2).Select(x => x.p).ExecuteDeleteAsync(Ct));
        Assert.Equal([1, 2, 4], (await db.QsPairs.Select(p => p.Value).ToListAsync(Ct)).Order());
    }
}
