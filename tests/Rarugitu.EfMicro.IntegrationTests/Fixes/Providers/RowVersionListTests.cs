using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>Lists of <c>xmin</c> row versions are sent as <c>xid[]</c>.</summary>
[Collection(TypesPostgreSqlCollection.Name)]
public sealed class RowVersionListTests(TypesPostgreSqlFixture fixture)
{
    [Fact]
    public async Task A_list_can_hold_row_versions()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new PvPgDb(fixture.Options<PvPgDb>());
        await using var transaction = await db.BeginTransactionAsync(ct);
        await db.PvPgTimes.Where(r => r.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(r => r.Span, TimeSpan.Zero), ct);
        var rows = await db.PvPgTimes.OrderBy(r => r.Id).ToListAsync(ct);
        List<uint> versions = [rows[0].Version, 1];

        Assert.NotEqual(rows[0].Version, rows[1].Version);
        Assert.Equal([1], await db.PvPgTimes.Where(r => versions.Contains(r.Version)).Select(r => r.Id).ToListAsync(ct));
        Assert.Equal([2, 3, 4], await db.PvPgTimes.Where(r => !versions.Contains(r.Version)).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(ct));
        await transaction.RollbackAsync(ct);
    }
}
