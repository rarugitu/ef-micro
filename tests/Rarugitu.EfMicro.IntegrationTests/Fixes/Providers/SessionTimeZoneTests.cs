using System.Linq.Expressions;
using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>
/// PostgreSQL converts between <c>timestamptz</c> and the other date and time types, and adds days and months to a
/// <c>timestamptz</c>, in the time zone of the session. The results must be .NET's in every session.
/// </summary>
[Collection(TypesPostgreSqlCollection.Name)]
public sealed class SessionTimeZoneTests(TypesPostgreSqlFixture fixture)
{
    public static readonly TheoryData<string> Zones = ["UTC", "America/New_York", "Europe/Berlin"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A context whose sessions use <paramref name="zone"/>.</summary>
    private PvPgDb Db(string zone)
        => new(new MicroContextOptionsBuilder<PvPgDb>()
            .UseNpgsql(new Npgsql.NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Timezone = zone }.ConnectionString).Options);

    /// <summary>The projection of every row is what .NET computes from the row, with the same <see cref="DateTime.Kind"/>.</summary>
    private static async Task SameAsync<TResult>(PvPgDb db, Expression<Func<PvPgTime, TResult>> selector)
    {
        static string Text(TResult value) => value is DateTime d ? $"{d:O} {d.Kind}" : $"{value}";
        var expected = (await db.PvPgTimes.OrderBy(r => r.Id).ToListAsync(Ct)).Select(selector.Compile()).Select(Text).ToList();

        Assert.Equal(expected, (await db.PvPgTimes.OrderBy(r => r.Id).Select(selector).ToListAsync(Ct)).Select(Text));
    }

    private static async Task SameIdsAsync(PvPgDb db, Expression<Func<PvPgTime, bool>> predicate)
    {
        var expected = (await db.PvPgTimes.OrderBy(r => r.Id).ToListAsync(Ct)).Where(predicate.Compile()).Select(r => r.Id).ToList();

        Assert.NotEmpty(expected);
        Assert.Equal(expected, await db.PvPgTimes.Where(predicate).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(Ct));
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task Date_is_the_day_of_the_value(string zone)
    {
        await using var db = Db(zone);

        await SameAsync(db, r => r.Ts.Date);
        await SameAsync(db, r => r.Day.Date);
        await SameAsync(db, r => r.Tz.Date);
        await SameIdsAsync(db, r => r.Ts.Date == new DateTime(2024, 1, 31));
        await SameIdsAsync(db, r => r.Day.Date == new DateTime(2024, 3, 5));
        await SameIdsAsync(db, r => r.Tz.Date == new DateTime(2023, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(
            [new DateTime(2024, 1, 31), new DateTime(2024, 2, 29), new DateTime(2024, 3, 10), new DateTime(2024, 10, 27)],
            await db.PvPgTimes.GroupBy(r => r.Ts.Date).OrderBy(g => g.Key).Select(g => g.Key).ToListAsync(Ct));

        // The projected day can be sent back.
        var day = (await db.PvPgTimes.OrderBy(r => r.Id).Select(r => r.Ts.Date).ToListAsync(Ct))[0];
        await SameIdsAsync(db, r => r.Ts >= day);
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task Adding_days_months_and_years_is_UTC_arithmetic(string zone)
    {
        await using var db = Db(zone);
        var three = 3;

        await SameAsync(db, r => r.Tz.AddDays(1));
        await SameAsync(db, r => r.Tz.AddMonths(1));
        await SameAsync(db, r => r.Tz.AddYears(1));
        await SameAsync(db, r => r.Tz2.AddDays(-three));
        await SameAsync(db, r => r.Tz2.AddMonths(three));
        await SameAsync(db, r => r.Tz2.AddDays(1.5));
        await SameAsync(db, r => r.Tz2.AddDays(1).AddHours(1).AddMonths(-1));
        await SameAsync(db, r => r.Off.AddDays(1));
        await SameAsync(db, r => r.Off.AddMonths(1));
        await SameAsync(db, r => r.Off.AddYears(-1));
        await SameAsync(db, r => r.Ts.AddDays(1));
        await SameAsync(db, r => r.Ts.AddMonths(1));
        await SameAsync(db, r => r.Day.AddMonths(1));
        await SameIdsAsync(db, r => r.Tz.AddMonths(1) == new DateTime(2023, 4, 1, 2, 0, 0, DateTimeKind.Utc));
        await SameIdsAsync(db, r => r.Tz.AddDays(1).Date == new DateTime(2023, 3, 2, 0, 0, 0, DateTimeKind.Utc));
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task Adding_a_TimeSpan_is_UTC_arithmetic(string zone)
    {
        await using var db = Db(zone);
        var span = new TimeSpan(200, 3, 0, 0);

        await SameAsync(db, r => r.Tz + r.Span);
        await SameAsync(db, r => r.Tz2 - r.Span);
        await SameAsync(db, r => r.Tz + span);
        await SameAsync(db, r => r.Off + span);
        await SameAsync(db, r => r.Off - r.Span);
        await SameAsync(db, r => r.Ts + span);
        await SameAsync(db, r => r.Ts - r.Span);
        await SameAsync(db, r => r.Day + r.Span);
        await SameIdsAsync(db, r => r.Tz + span > r.Tz2);
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task Updates_store_the_dates_DotNet_computes(string zone)
    {
        await using var db = Db(zone);
        var expected = (await db.PvPgTimes.OrderBy(r => r.Id).ToListAsync(Ct)).Select(r => (r.Tz.AddMonths(1), r.Off.AddDays(1), r.Day.AddDays(1), r.Ts.Date)).ToList();
        await using var transaction = await db.BeginTransactionAsync(Ct);

        await db.PvPgTimes.ExecuteUpdateAsync(
            s => s.SetProperty(r => r.Tz, r => r.Tz.AddMonths(1)).SetProperty(r => r.Off, r => r.Off.AddDays(1)).SetProperty(r => r.Day, r => r.Day.AddDays(1)).SetProperty(r => r.Ts, r => r.Ts.Date),
            Ct);

        Assert.Equal(expected, (await db.PvPgTimes.OrderBy(r => r.Id).ToListAsync(Ct)).Select(r => (r.Tz, r.Off, r.Day, r.Ts)));
        await transaction.RollbackAsync(Ct);
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task Differences_from_a_captured_value_use_the_type_of_the_column(string zone)
    {
        await using var db = Db(zone);
        var local = new DateTime(2024, 1, 30, 23, 30, 0);
        var utc = DateTime.SpecifyKind(local, DateTimeKind.Utc);

        await SameAsync(db, r => (r.Ts - local).TotalHours);
        await SameAsync(db, r => (local - r.Ts).TotalMinutes);
        await SameAsync(db, r => r.Ts - local);
        await SameAsync(db, r => (r.Day - local).TotalHours);
        await SameAsync(db, r => (local - r.Day).TotalHours);
        await SameAsync(db, r => (r.Day - utc).TotalHours);
        await SameAsync(db, r => r.Day - local);
        await SameAsync(db, r => local - r.Day);
        await SameAsync(db, r => (r.Tz - utc).TotalHours);
        await SameAsync(db, r => (utc - r.Tz).TotalDays);
        await SameAsync(db, r => utc - r.Tz);
        await SameIdsAsync(db, r => (r.Ts - local).TotalHours == 24);

        var wrongKind = await Assert.ThrowsAsync<InvalidOperationException>(() => db.PvPgTimes.Select(r => (r.Ts - utc).TotalHours).ToListAsync(Ct));
        Assert.Contains("Kind=Utc", wrongKind.Message);
        wrongKind = await Assert.ThrowsAsync<InvalidOperationException>(() => db.PvPgTimes.Select(r => (r.Tz - local).TotalHours).ToListAsync(Ct));
        Assert.Contains("Kind=Unspecified", wrongKind.Message);
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task Differences_of_columns_do_not_depend_on_their_types(string zone)
    {
        await using var db = Db(zone);

        await SameAsync(db, r => r.Day - r.Day2);
        await SameAsync(db, r => (r.Day - r.Day2).TotalDays);
        await SameAsync(db, r => r.Day.Date - r.Day2.Date);
        await SameAsync(db, r => (r.Ts - r.Day).TotalHours);
        await SameAsync(db, r => r.Tz2 - r.Tz);
        await SameAsync(db, r => (r.Tz - r.Ts).TotalHours);
        await SameAsync(db, r => (r.Day - r.Tz).TotalHours);
        await SameAsync(db, r => r.Ts - r.Ts.Date);
        await SameAsync(db, r => (r.Tz - r.Tz.Date).TotalHours);
        await SameIdsAsync(db, r => r.Day - r.Day2 == TimeSpan.FromDays(4));
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task Time_added_to_a_date_column_is_kept(string zone)
    {
        await using var db = Db(zone);
        var noon = new DateTime(2024, 3, 5, 12, 0, 0);

        await SameAsync(db, r => r.Day.AddHours(12));
        await SameAsync(db, r => r.Day.AddDays(1).AddSeconds(-1));
        await SameAsync(db, r => r.Day.AddHours(12).Hour);
        await SameIdsAsync(db, r => r.Day.AddHours(12) == noon);
        await SameIdsAsync(db, r => r.Day.AddHours(11) < noon);
    }
}
