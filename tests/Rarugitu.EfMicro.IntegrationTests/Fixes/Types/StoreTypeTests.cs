using System.Linq.Expressions;
using Npgsql;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

/// <summary>
/// S-3 on PostgreSQL: with <c>HasColumnType</c> the parameters kept the CLR type's default (text, timestamptz), so
/// <c>jsonb</c> writes failed (42804) and comparisons failed (42883), <c>citext</c> comparisons were case-sensitive, native
/// enums stored as names failed, and <c>timestamp without time zone</c> values read back could not be written back, while
/// UTC values were shifted by the session time zone.
/// </summary>
[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlStoreTypeTests(TypesPostgreSqlFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TypesPgStoreType Row() => new()
    {
        Json = """{"a": 1, "b": [true, null]}""",
        JsonText = """{"b":2}""",
        Ci = "Hello",
        Local = new DateTime(2026, 7, 2, 23, 30, 5),
        LocalShort = new DateTime(2026, 7, 2, 23, 30, 5, 123),
        Instant = new DateTime(2026, 7, 2, 23, 30, 5, DateTimeKind.Utc),
        Day = new DateTime(2026, 7, 2),
        Uid = new Guid("4f9a2c1e-0000-4000-8000-0000000000aa"),
        Amount = 12.345m,
        Code = "code",
        Fixed = "ab",
        Mood = TypesMood.Happy,
        MoodName = "Sad",
    };

    private TypesPgStoreTypeDb Db() => new(fixture.Options<TypesPgStoreTypeDb>());

    private static async Task<TypesPgStoreType> InsertAsync(TypesPgStoreTypeDb db)
    {
        var row = Row();
        await db.TypesPgStoreTypes.InsertAsync(row, Ct);
        return row;
    }

    private static Task<List<int>> Ids(TypesPgStoreTypeDb db, int id, Expression<Func<TypesPgStoreType, bool>> predicate)
        => db.TypesPgStoreTypes.Where(r => r.Id == id).Where(predicate).Select(r => r.Id).ToListAsync(Ct);

    [Fact]
    public async Task Rows_round_trip_through_every_store_type()
    {
        await using var db = Db();
        var row = await InsertAsync(db);

        var read = await db.TypesPgStoreTypes.SingleAsync(r => r.Id == row.Id, Ct);

        Assert.Equal(row.Json, read.Json);
        Assert.Equal(row.JsonText, read.JsonText);
        Assert.Equal("Hello", read.Ci);
        Assert.Equal((row.Local, DateTimeKind.Unspecified), (read.Local, read.Local.Kind));
        Assert.Equal(row.LocalShort, read.LocalShort);
        Assert.Equal((row.Instant, DateTimeKind.Utc), (read.Instant, read.Instant.Kind));
        Assert.Equal(row.Day, read.Day);
        Assert.Equal(row.Uid, read.Uid);
        Assert.Equal(row.Amount, read.Amount);
        Assert.Equal(row.Code, read.Code);
        Assert.Equal("ab  ", read.Fixed);
        Assert.Equal((TypesMood.Happy, "Sad"), (read.Mood, read.MoodName));

        // Values read back (Kind=Unspecified for timestamp and date) are written back unchanged.
        read.Mood = TypesMood.Sad;
        await db.TypesPgStoreTypes.UpdateAsync(read, Ct);
        Assert.Equal("Sad", await fixture.ScalarAsync($"SELECT \"Mood\"::text FROM \"TypesPgStoreTypes\" WHERE \"Id\" = {row.Id}", Ct));
    }

    [Fact]
    public async Task Parameters_compare_with_the_column_type()
    {
        await using var db = Db();
        var row = await InsertAsync(db);
        var json = """{"b":[true,null],"a":1}""";
        var ci = "HELLO";
        var local = row.Local;
        var localShort = row.LocalShort;
        var day = row.Day;
        var uid = row.Uid;
        var amount = 12.345m;
        var code = "code";
        var fixedValue = "ab";
        var mood = TypesMood.Happy;

        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Json == json));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Ci == ci));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Ci == "hELLo"));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Local == local && r.LocalShort == localShort && r.Day == day));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Uid == uid));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Amount == amount && r.Code == code && r.Fixed == fixedValue));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Mood == mood && r.Mood == TypesMood.Happy));
        Assert.Empty(await Ids(db, row.Id, r => r.Mood != mood));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.MoodName == "Sad"));
    }

    [Fact]
    public async Task Lists_compare_with_the_column_type()
    {
        await using var db = Db();
        var row = await InsertAsync(db);
        List<string> jsons = ["""{"b":[true,null],"a":1}"""];
        List<string> cis = ["HELLO"];
        List<DateTime> locals = [row.Local];
        List<DateTime> days = [row.Day];
        List<string> codes = ["code"];
        List<string> fixedValues = ["ab"];
        List<TypesMood> moods = [TypesMood.Happy];

        Assert.Equal([row.Id], await Ids(db, row.Id, r => jsons.Contains(r.Json)));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => cis.Contains(r.Ci)));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => locals.Contains(r.Local) && days.Contains(r.Day)));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => codes.Contains(r.Code) && fixedValues.Contains(r.Fixed)));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => moods.Contains(r.Mood) && !new[] { TypesMood.Sad }.Contains(r.Mood)));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => new[] { "Sad", "Happy" }.Contains(r.MoodName)));
    }

    [Fact]
    public async Task Set_based_updates_send_the_column_type()
    {
        await using var db = Db();
        var row = await InsertAsync(db);
        var json = """{"c": 3}""";
        var local = new DateTime(2027, 1, 2, 3, 4, 5);
        var mood = TypesMood.Sad;

        var updated = await db.TypesPgStoreTypes.Where(r => r.Id == row.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Json, json).SetProperty(r => r.Local, local).SetProperty(r => r.Mood, mood).SetProperty(r => r.Ci, "World"), Ct);
        var read = await db.TypesPgStoreTypes.SingleAsync(r => r.Id == row.Id, Ct);

        Assert.Equal(1, updated);
        Assert.Equal((json, local, mood, "World"), (read.Json, read.Local, read.Mood, read.Ci));
    }

    [Fact]
    public async Task Local_date_times_do_not_depend_on_the_session_time_zone()
    {
        await using var dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Timezone = "Europe/Warsaw" }.ConnectionString);
        await using var db = new TypesPgStoreTypeDb(new MicroContextOptionsBuilder<TypesPgStoreTypeDb>().UseNpgsql(dataSource).Options);
        var row = await InsertAsync(db);

        var read = await db.TypesPgStoreTypes.SingleAsync(r => r.Id == row.Id, Ct);
        var utcNow = DateTime.UtcNow;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.TypesPgStoreTypes.Where(r => r.Local < utcNow).ToListAsync(Ct));

        Assert.Equal("2026-07-02 23:30:05", await fixture.ScalarAsync($"SELECT \"Local\"::text FROM \"TypesPgStoreTypes\" WHERE \"Id\" = {row.Id}", Ct));
        Assert.Equal("2026-07-02", await fixture.ScalarAsync($"SELECT \"Day\"::text FROM \"TypesPgStoreTypes\" WHERE \"Id\" = {row.Id}", Ct));
        Assert.Equal("2026-07-02 23:30:05", await fixture.ScalarAsync($"SELECT (\"Instant\" AT TIME ZONE 'UTC')::text FROM \"TypesPgStoreTypes\" WHERE \"Id\" = {row.Id}", Ct));
        Assert.Equal((row.Local, row.Day, row.Instant), (read.Local, read.Day, read.Instant));
        Assert.StartsWith("EF Micro:", error.Message);
        Assert.Contains("Kind=Utc", error.Message);
    }
}

/// <summary>
/// S-3 on SQL Server: with <c>HasColumnType</c> the parameters kept the CLR type's default (decimal(18,2), nvarchar,
/// datetime2), so decimals were truncated to 2 places, <c>datetime</c> columns were compared with <c>datetime2</c> values
/// (a stored .123 did not equal .123), and literals used formats <c>datetime</c> rejects.
/// </summary>
[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerStoreTypeTests(TypesSqlServerFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TypesSqlStoreType Row() => new()
    {
        Amount = 1.23456m,
        Numeric = 12.345m,
        Money = 12.34567m,
        SmallMoney = 12.3456m,
        Ansi = "abc",
        AnsiFixed = "ab",
        Unicode = "zażółć",
        UnicodeFixed = "ab",
        Text = "hello text",
        NText = "zażółć ntext",
        Legacy = new DateTime(2026, 7, 2, 23, 30, 5, 123).AddTicks(4567),
        Small = new DateTime(2026, 7, 2, 23, 30, 0),
        Precise = new DateTime(2026, 7, 2, 23, 30, 5, 123).AddTicks(4567),
        Day = new DateTime(2026, 7, 2),
        Time = new TimeSpan(0, 1, 2, 3, 456),
        Fixed = [1, 2, 3, 4],
    };

    private TypesSqlStoreTypeDb Db() => new(fixture.Options<TypesSqlStoreTypeDb>());

    private static async Task<TypesSqlStoreType> InsertAsync(TypesSqlStoreTypeDb db)
    {
        var row = Row();
        await db.TypesSqlStoreTypes.InsertAsync(row, Ct);
        return row;
    }

    private static Task<List<int>> Ids(TypesSqlStoreTypeDb db, int id, Expression<Func<TypesSqlStoreType, bool>> predicate)
        => db.TypesSqlStoreTypes.Where(r => r.Id == id).Where(predicate).Select(r => r.Id).ToListAsync(Ct);

    [Fact]
    public async Task Rows_round_trip_through_every_store_type()
    {
        await using var db = Db();
        var row = await InsertAsync(db);

        var read = await db.TypesSqlStoreTypes.SingleAsync(r => r.Id == row.Id, Ct);

        // The database rounds to the column's scale (the parameters are not truncated first).
        Assert.Equal(1.2346m, read.Amount);
        Assert.Equal(12.345m, read.Numeric);
        Assert.Equal(12.3457m, read.Money);
        Assert.Equal(12.3456m, read.SmallMoney);
        Assert.Equal(("abc", "ab  ", "zażółć", "ab  "), (read.Ansi, read.AnsiFixed, read.Unicode, read.UnicodeFixed));
        Assert.Equal(("hello text", "zażółć ntext"), (read.Text, read.NText));
        Assert.Equal(new DateTime(2026, 7, 2, 23, 30, 5, 123), read.Legacy);
        Assert.Equal(row.Small, read.Small);
        Assert.Equal(new DateTime(2026, 7, 2, 23, 30, 5, 123), read.Precise);
        Assert.Equal(row.Day, read.Day);
        Assert.Equal(row.Time, read.Time);
        Assert.Equal(row.Fixed, read.Fixed);
        await db.TypesSqlStoreTypes.UpdateAsync(read, Ct);
    }

    [Fact]
    public async Task Parameters_compare_with_the_column_type()
    {
        await using var db = Db();
        var row = await InsertAsync(db);
        var amount = 1.2346m;
        var unrounded = 1.23456m;
        var money = 12.3457m;
        var ansi = "abc";
        var fixedValue = "ab";
        var unicode = "zażółć";
        var legacy = new DateTime(2026, 7, 2, 23, 30, 5, 123);
        var small = row.Small;
        var precise = new DateTime(2026, 7, 2, 23, 30, 5, 123);
        var day = row.Day;
        var time = row.Time;
        var bytes = new byte[] { 1, 2, 3, 4 };

        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Amount == amount && r.Money == money));
        Assert.Empty(await Ids(db, row.Id, r => r.Amount == unrounded));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Ansi == ansi && r.AnsiFixed == fixedValue && r.Unicode == unicode && r.UnicodeFixed == fixedValue));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Text.Contains("text") && r.NText.Contains("ółć")));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Legacy == legacy && r.Small == small && r.Precise == precise && r.Day == day && r.Time == time));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Fixed == bytes));
    }

    [Fact]
    public async Task Lists_and_literals_compare_with_the_column_type()
    {
        await using var db = Db();
        var row = await InsertAsync(db);
        List<string> ansis = ["abc", "xyz"];
        List<DateTime> legacies = [new DateTime(2026, 7, 2, 23, 30, 5, 123)];
        List<decimal> amounts = [1.2346m];

        Assert.Equal([row.Id], await Ids(db, row.Id, r => ansis.Contains(r.Ansi) && legacies.Contains(r.Legacy) && amounts.Contains(r.Amount)));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => r.Ansi == "abc" && r.Legacy == new DateTime(2026, 7, 2, 23, 30, 5, 123)));
        Assert.Equal([row.Id], await Ids(db, row.Id, r => new[] { "abc" }.Contains(r.Ansi) && new[] { 1.2346m }.Contains(r.Amount)));
    }

    [Fact]
    public async Task Long_lists_keep_the_values_of_legacy_date_times()
    {
        await using var db = Db();
        var row = await InsertAsync(db);
        var legacies = Enumerable.Range(1, 2499).Select(i => new DateTime(2001, 1, 1).AddMinutes(i)).Append(new DateTime(2026, 7, 2, 23, 30, 5, 123)).ToList();
        var smalls = Enumerable.Range(1, 2499).Select(i => new DateTime(2001, 1, 1).AddMinutes(i)).Append(row.Small).ToList();
        var texts = Enumerable.Range(1, 2499).Select(i => "value " + i).Append("abc").ToList();

        Assert.Equal([row.Id], await Ids(db, row.Id, r => legacies.Contains(r.Legacy) && smalls.Contains(r.Small) && texts.Contains(r.Ansi)));
    }

    [Fact]
    public async Task ToQueryString_runs_as_printed()
    {
        await using var db = Db();
        var row = await InsertAsync(db);
        var legacy = new DateTime(2026, 7, 2, 23, 30, 5, 123);
        var ansi = "abc";
        var amount = 1.2346m;

        var sql = db.TypesSqlStoreTypes.Where(r => r.Id == row.Id && r.Legacy == legacy && r.Ansi == ansi && r.Amount == amount).Select(r => r.Id).ToQueryString();

        Assert.Equal(row.Id, await fixture.ScalarAsync(sql, Ct));
    }
}
