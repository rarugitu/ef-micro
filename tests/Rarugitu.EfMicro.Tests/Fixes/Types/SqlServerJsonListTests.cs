using System.Globalization;

namespace Rarugitu.EfMicro.Tests.Fixes.Types;

/// <summary>
/// Q-13: SQL Server lists of more than ~2,000 values are sent as one JSON array read with OPENJSON. Values were
/// formatted with <c>IFormattable.ToString(null, InvariantCulture)</c>: a TimeOnly lost its seconds (<c>01:02</c>), a
/// DateOnly became <c>01/13/2024</c>; decimals were read back with the column's scale (rounded).
/// </summary>
public sealed class SqlServerJsonListTests
{
    private static string Sql<T>(Func<TypesConstantDb, List<T>, IQueryable<int>> query, Func<int, T> value)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
        try
        {
            using var db = TypesConstantDb.SqlServer();
            var values = Enumerable.Range(0, 2500).Select(value).ToList();
            return query(db, values).ToQueryString();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void TimeOnly_values_keep_every_digit()
    {
        var sql = Sql((db, times) => db.Items.Where(i => times.Contains(i.Time)).Select(i => i.Id), i => new TimeOnly(1, 2, 3).Add(TimeSpan.FromTicks(4567890 + i)));

        Assert.Contains("[\"01:02:03.4567890\",\"01:02:03.4567891\",", sql);
        Assert.Contains("WITH ([value] time '$')", sql);
    }

    [Fact]
    public void DateOnly_values_are_ISO_dates()
    {
        var sql = Sql((db, days) => db.Items.Where(i => days.Contains(i.Day)).Select(i => i.Id), i => new DateOnly(2024, 1, 13).AddDays(i));

        Assert.Contains("[\"2024-01-13\",\"2024-01-14\",", sql);
        Assert.Contains("WITH ([value] date '$')", sql);
    }

    [Fact]
    public void TimeSpan_DateTime_and_DateTimeOffset_values_are_ISO_values()
    {
        var spans = Sql((db, values) => db.Items.Where(i => values.Contains(i.Span)).Select(i => i.Id), i => new TimeSpan(0, 1, 2, 3, 456).Add(TimeSpan.FromTicks(i)));
        var instants = Sql((db, values) => db.Items.Where(i => values.Contains(i.At)).Select(i => i.Id), i => new DateTime(2024, 1, 13, 1, 2, 3, DateTimeKind.Utc).AddTicks(i));
        var offsets = Sql(
            (db, values) => db.Items.Where(i => values.Contains(i.AtOffset)).Select(i => i.Id),
            i => new DateTimeOffset(2024, 1, 13, 1, 2, 3, TimeSpan.FromHours(2)).AddTicks(i));

        Assert.Contains("[\"01:02:03.4560000\",\"01:02:03.4560001\",", spans);
        Assert.Contains("[\"2024-01-13T01:02:03.0000000\",\"2024-01-13T01:02:03.0000001\",", instants);
        Assert.Contains("WITH ([value] datetime2 '$')", instants);
        Assert.Contains("[\"2024-01-13T01:02:03.0000000\\u002B02:00\",", offsets); // '+' is escaped in JSON
        Assert.Contains("WITH ([value] datetimeoffset '$')", offsets);
    }

    [Fact]
    public void Decimal_values_are_read_with_their_own_digits()
    {
        var sql = Sql((db, values) => db.Items.Where(i => values.Contains(i.Amount)).Select(i => i.Id), i => 1.5m + i / 1000m);

        Assert.Contains("[1.5,1.501,1.502,", sql);
        Assert.Contains("WITH ([value] decimal(19,3) '$')", sql);
    }
}
