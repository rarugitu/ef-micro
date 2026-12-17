using Microsoft.Data.SqlClient;
using Npgsql;
using NpgsqlTypes;
using Rarugitu.EfMicro.PostgreSql.Storage;
using Rarugitu.EfMicro.SqlServer.Storage;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

/// <summary>
/// S-6: TimeSpan constants of 24 hours or more, negative ones and fractions. PostgreSQL rendered <c>INTERVAL '1.06:00:00'</c>
/// (read as 1.06 seconds); SQL Server's <c>time</c> cannot hold such values, so EF Micro must refuse them clearly.
/// </summary>
public abstract class TimeSpanLiteralTests(TypesFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan[] PostgreSqlSeed =
    [
        new(1, 6, 0, 0),
        new(0, -1, -2, -3),
        new(-1, -6, 0, 0),
        new(0, 0, 0, 1, 500),
        new(10, 0, 0, 0, 0, 1),
    ];

    public static readonly TheoryData<long> Values =
    [
        new TimeSpan(30, 0, 0).Ticks,
        new TimeSpan(-1, -2, -3).Ticks,
        new TimeSpan(-30, 0, 0).Ticks,
        new TimeSpan(0, 0, 0, 1, 500).Ticks,
        new TimeSpan(10, 0, 0, 0, 0, 1).Ticks,
        TimeSpan.Zero.Ticks,
        new TimeSpan(23, 59, 59).Ticks,
        new TimeSpan(-0, 0, 0, 0, -1).Ticks,
        new TimeSpan(400, 1, 2, 3, 4, 5).Ticks,
    ];

    private TypesJobDb Db() => new(fixture.Options<TypesJobDb>());

    [Fact]
    public async Task Constant_of_thirty_hours_matches_the_row()
    {
        await using var db = Db();
        var query = db.TypesJobs.Where(j => j.Timeout == new TimeSpan(30, 0, 0)).Select(j => j.Id);
        if (fixture.IsSqlServer)
        {
            // SQL Server's time type stops at 23:59:59.9999999: a clear error, not a wrong value.
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => query.ToListAsync(Ct));
            Assert.Contains("EF Micro", error.Message);
            Assert.Contains("time", error.Message);
            return;
        }

        Assert.Equal([1], await query.ToListAsync(Ct));
    }

    [Fact]
    public async Task Negative_constants_match_their_rows()
    {
        Assert.SkipWhen(fixture.IsSqlServer, "SQL Server's time type has no negative values.");
        await using var db = Db();

        var minusOneHour = await db.TypesJobs.Where(j => j.Timeout == new TimeSpan(-1, -2, -3)).Select(j => j.Id).ToListAsync(Ct);
        var minusThirtyHours = await db.TypesJobs.Where(j => j.Timeout == new TimeSpan(-30, 0, 0)).Select(j => j.Id).ToListAsync(Ct);
        var belowZero = await db.TypesJobs.Where(j => j.Timeout < new TimeSpan(0, 0, -1)).OrderBy(j => j.Id).Select(j => j.Id).ToListAsync(Ct);

        Assert.Equal([2], minusOneHour);
        Assert.Equal([3], minusThirtyHours);
        Assert.Equal(PostgreSqlSeed.Select((t, i) => (t, Id: i + 1)).Where(x => x.t < new TimeSpan(0, 0, -1)).Select(x => x.Id), belowZero);
    }

    [Fact]
    public async Task Fractions_and_long_spans_match_their_rows()
    {
        await using var db = Db();

        var fraction = await db.TypesJobs.Where(j => j.Timeout == new TimeSpan(0, 0, 0, 1, 500)).Select(j => j.Id).ToListAsync(Ct);
        Assert.Equal([4], fraction);

        if (!fixture.IsSqlServer)
        {
            var tenDays = await db.TypesJobs.Where(j => j.Timeout == new TimeSpan(10, 0, 0, 0, 0, 1)).Select(j => j.Id).ToListAsync(Ct);
            var longer = await db.TypesJobs.Where(j => j.Timeout > new TimeSpan(1, 5, 59, 59)).OrderBy(j => j.Id).Select(j => j.Id).ToListAsync(Ct);
            Assert.Equal([5], tenDays);
            Assert.Equal(PostgreSqlSeed.Select((t, i) => (t, Id: i + 1)).Where(x => x.t > new TimeSpan(1, 5, 59, 59)).Select(x => x.Id), longer);
        }
    }

    /// <summary>The literal itself (still used where a value is rendered) denotes the same interval Npgsql sends for the value.</summary>
    [Theory]
    [MemberData(nameof(Values))]
    public async Task PostgreSql_interval_literal_equals_the_parameter(long ticks)
    {
        Assert.SkipWhen(fixture.IsSqlServer, "PostgreSQL literal.");
        var value = new TimeSpan(ticks);
        var literal = NpgsqlTypeMappingSource.Instance.GetMapping(typeof(TimeSpan)).GenerateSqlLiteral(value);

        var equal = await fixture.ScalarAsync($"SELECT {literal} = @p", Ct, new NpgsqlParameter("p", NpgsqlDbType.Interval) { Value = value });
        var read = await fixture.ScalarAsync($"SELECT {literal}", Ct);

        Assert.Equal(true, equal);
        Assert.Equal(value, read);
    }

    /// <summary>SQL Server's <c>time</c> holds 00:00:00 to 23:59:59.9999999: in-range literals are exact, others are refused.</summary>
    [Theory]
    [MemberData(nameof(Values))]
    public async Task SqlServer_time_literal_is_exact_or_refused(long ticks)
    {
        Assert.SkipUnless(fixture.IsSqlServer, "SQL Server literal.");
        var value = new TimeSpan(ticks);
        var mapping = SqlServerTypeMappingSource.Instance.GetMapping(typeof(TimeSpan));
        if (value < TimeSpan.Zero || value >= TimeSpan.FromDays(1))
        {
            var error = Assert.Throws<InvalidOperationException>(() => mapping.GenerateSqlLiteral(value));
            Assert.Contains("EF Micro", error.Message);
            return;
        }

        var literal = mapping.GenerateSqlLiteral(value);
        var equal = await fixture.ScalarAsync($"SELECT CASE WHEN CAST({literal} AS time) = @p THEN 1 ELSE 0 END", Ct, new SqlParameter("p", System.Data.SqlDbType.Time) { Value = value });
        Assert.Equal(1, equal);
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlTimeSpanLiteralTests(TypesPostgreSqlFixture fixture) : TimeSpanLiteralTests(fixture);

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerTimeSpanLiteralTests(TypesSqlServerFixture fixture) : TimeSpanLiteralTests(fixture);
