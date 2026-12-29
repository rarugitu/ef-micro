using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>
/// SQL Server's <c>date</c> has no time part (<c>DATEADD</c> and <c>DATEPART</c> reject it), <c>smalldatetime</c> holds whole
/// minutes, <c>datetime</c> 1/300 seconds and <c>datetime2(0)</c> whole seconds: time arithmetic on them is computed as <c>datetime2</c>.
/// </summary>
[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerDateTimeTests(TypesSqlServerFixture fixture) : ProviderTestBase(fixture)
{
    [Fact]
    public async Task Time_can_be_added_to_and_read_from_a_Date()
    {
        await using var db = Db();
        var half = 0.5;
        var afternoon = new DateTime(2024, 3, 10, 13, 0, 0);

        await SameSqlRowAsync(r => r.Off.Date.AddHours(1));
        await SameAsync(db.PvRows, r => r.Id, r => new { A = r.At.Date.AddHours(1), B = r.At.Date.AddDays(1).AddSeconds(-1), C = r.At.Date.AddDays(half), D = r.At.Date.AddMonths(1) });
        await SameAsync(db.PvRows, r => r.Id, r => new { A = r.At.Date.Hour, B = r.At.Date.AddDays(1).Minute, C = r.At.Date.AddHours(5).Hour, D = r.At.Date.Year });
        await SameAsync(db.PvRows, r => r.Id, r => new { A = r.Day.AddHours(1), B = r.Day.Hour, C = r.Day.AddDays(1).AddMilliseconds(-1), D = r.Day.AddDays(1) });
        await SameAsync(db.PvRows, r => r.Id, r => (r.A ? r.At.Date : r.At).AddHours(1));
        await SameAsync(db.PvRows, r => r.Id, r => new { A = (r.At - r.At.Date).TotalHours, B = (r.At.Date - afternoon).TotalHours, C = (r.At - r.Day).TotalDays });
        await SameIdsAsync(r => r.At < r.At.Date.AddHours(12));
        await SameIdsAsync(r => r.Day.AddHours(13) == afternoon);
        await SameIdsAsync(r => r.At.Date == afternoon);
        Assert.Equal(
            [new DateTime(2024, 1, 31, 1, 0, 0), new DateTime(2024, 3, 10, 1, 0, 0), new DateTime(2024, 11, 3, 1, 0, 0)],
            await db.PvRows.Select(r => r.At.Date).Distinct().OrderBy(d => d).Select(d => d.AddHours(1)).ToListAsync(Ct));
    }

    [Fact]
    public async Task Long_lists_compare_a_Date_with_the_whole_value()
    {
        await using var db = Db();
        var days = Enumerable.Range(0, 1024).Select(i => new DateTime(2000, 1, 1).AddDays(i)).ToList();
        List<DateTime> midnight = [.. days, new DateTime(2024, 3, 10)], noon = [.. days, new DateTime(2024, 3, 10, 12, 0, 0)];

        Assert.Equal([1], await db.PvRows.Where(r => midnight.Contains(r.At.Date)).Select(r => r.Id).ToListAsync(Ct));
        Assert.Empty(await db.PvRows.Where(r => noon.Contains(r.At.Date)).Select(r => r.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Small_units_are_not_lost_on_coarse_types()
    {
        await SameSqlRowAsync(r => new { A = r.Small.AddSeconds(20), B = r.Small.AddSeconds(40), C = r.Small.AddMilliseconds(1), D = r.Small.AddMinutes(1.5), E = r.Small.AddMinutes(1) });
        await SameSqlRowAsync(r => new { A = r.Legacy.AddMilliseconds(1), B = r.Legacy.AddMilliseconds(5), C = r.Legacy.AddSeconds(20), D = r.Legacy.AddMinutes(-1) });
        await SameSqlRowAsync(r => new { A = r.Whole.AddMilliseconds(1), B = r.Whole.AddDays(0.000005), C = r.Whole.AddSeconds(1), D = r.Small.Second });
    }
}
