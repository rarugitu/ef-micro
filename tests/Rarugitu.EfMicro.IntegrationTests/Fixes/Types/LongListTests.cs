using Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

/// <summary>
/// Q-13: lists of more than ~2,000 values (one JSON array read with OPENJSON on SQL Server, an array on PostgreSQL)
/// must match the same rows as short lists: date/time values keep every digit, decimals are not rounded to the column.
/// </summary>
public abstract class LongListTests(TypesFixture fixture)
{
    private const int Length = 2500;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TypesValueDb Db() => new(fixture.Options<TypesValueDb>());

    /// <summary><paramref name="match"/> after <see cref="Length"/> - 1 values that match no row.</summary>
    private static List<T> LongList<T>(Func<int, T> filler, T match) => [.. Enumerable.Range(1, Length - 1).Select(filler), match];

    [Fact]
    public async Task Date_and_time_values_keep_every_digit()
    {
        await using var db = Db();
        var times = LongList(i => new TimeOnly(20, 0).Add(TimeSpan.FromSeconds(i)), new TimeOnly(4, 5, 6, 250));
        var days = LongList(i => new DateOnly(2001, 1, 1).AddDays(i), new DateOnly(2031, 2, 4));
        var spans = LongList(i => TimeSpan.FromHours(10).Add(TimeSpan.FromSeconds(i)), new TimeSpan(2, 0, 30));
        var instants = LongList(i => new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i), new DateTime(2031, 2, 3, 4, 5, 6, 500, DateTimeKind.Utc));
        var offsets = LongList(i => new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(i), new DateTimeOffset(2031, 2, 3, 7, 5, 6, TimeSpan.FromHours(2)));

        Assert.Equal([2], await db.TypesValues.Where(v => times.Contains(v.Time)).Select(v => v.Id).ToListAsync(Ct));
        Assert.Equal([2], await db.TypesValues.Where(v => days.Contains(v.Day)).Select(v => v.Id).ToListAsync(Ct));
        Assert.Equal([2], await db.TypesValues.Where(v => spans.Contains(v.Span)).Select(v => v.Id).ToListAsync(Ct));
        Assert.Equal([2], await db.TypesValues.Where(v => instants.Contains(v.At)).Select(v => v.Id).ToListAsync(Ct));
        Assert.Equal([2], await db.TypesValues.Where(v => offsets.Contains(v.AtOffset)).Select(v => v.Id).ToListAsync(Ct));
    }

    [Theory]
    [InlineData(1024)]
    [InlineData(1025)]
    public async Task Binary_values_are_sent_as_bytes(int length)
    {
        await using var db = Db();
        List<byte[]> data = [.. Enumerable.Range(1, length - 1).Select(i => new byte[] { 1, (byte)i, (byte)(i >> 8), 1 }), [0xCA, 0xFE]];

        Assert.Equal([1], await db.TypesValues.Where(v => data.Contains(v.Data)).Select(v => v.Id).ToListAsync(Ct));
        Assert.Equal([2], await db.TypesValues.Where(v => !data.Contains(v.Data)).Select(v => v.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Decimal_values_are_not_rounded_to_the_column()
    {
        await using var db = Db();
        var near = LongList(i => 100_000m + i, 10.50001m);
        var exact = LongList(i => 100_000m + i, 10.5m);

        Assert.Empty(await db.TypesValues.Where(v => near.Contains(v.Amount)).Select(v => v.Id).ToListAsync(Ct));
        Assert.Equal([1], await db.TypesValues.Where(v => exact.Contains(v.Amount)).Select(v => v.Id).ToListAsync(Ct));
        Assert.Equal([2], await db.TypesValues.Where(v => !exact.Contains(v.Amount)).Select(v => v.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Text_is_not_cut_to_the_length_of_the_column()
    {
        await using var db = new PvDb(fixture.Options<PvDb>());

        // 1,025 values: the first count sent as JSON to SQL Server. The column is nvarchar(5) and holds "abcde".
        List<string> suffixed = [.. Enumerable.Range(0, 1024).Select(i => $"q{i}"), "abcdeXYZ"];
        List<string> exact = [.. Enumerable.Range(0, 1024).Select(i => $"q{i}"), "abcde"];
        await using var transaction = await db.BeginTransactionAsync(Ct);

        Assert.Equal([1], await db.PvRows.Where(r => exact.Contains(r.Code)).Select(r => r.Id).ToListAsync(Ct));
        Assert.Empty(await db.PvRows.Where(r => suffixed.Contains(r.Code)).ToListAsync(Ct));
        Assert.Equal(3, await db.PvRows.CountAsync(r => !suffixed.Contains(r.Code), Ct));
        Assert.Equal(0, await db.PvRows.Where(r => suffixed.Contains(r.Code)).ExecuteDeleteAsync(Ct));
        await transaction.RollbackAsync(Ct);
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlLongListTests(TypesPostgreSqlFixture fixture) : LongListTests(fixture);

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerLongListTests(TypesSqlServerFixture fixture) : LongListTests(fixture);
