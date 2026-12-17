using Rarugitu.EfMicro.PostgreSql.Storage;
using Rarugitu.EfMicro.SqlServer.Storage;

namespace Rarugitu.EfMicro.Tests.Fixes.Types;

/// <summary>S-6: TimeSpan literals for spans of a day or more, negative spans and fractions.</summary>
public sealed class TimeSpanLiteralSqlTests
{
    [Theory]
    [InlineData(0L, "INTERVAL '00:00:00'")]
    [InlineData(1_080_000_000_000L, "INTERVAL '1 days 06:00:00'")] // 30 h
    [InlineData(-37_230_000_000L, "INTERVAL '-01:02:03'")]
    [InlineData(-1_080_000_000_000L, "INTERVAL '-1 days -06:00:00'")]
    [InlineData(15_000_000L, "INTERVAL '00:00:01.5'")]
    [InlineData(8_640_000_000_010L, "INTERVAL '10 days 00:00:00.000001'")]
    [InlineData(-10_000L, "INTERVAL '-00:00:00.001'")]
    [InlineData(9L, "INTERVAL '00:00:00'")] // below PostgreSQL's microsecond precision, truncated like Npgsql does
    public void PostgreSql_interval_literal_keeps_days_signs_and_fractions(long ticks, string expected)
        => Assert.Equal(expected, NpgsqlTypeMappingSource.Instance.GetMapping(typeof(TimeSpan)).GenerateSqlLiteral(new TimeSpan(ticks)));

    [Theory]
    [InlineData(0L, "'00:00:00'")]
    [InlineData(216_000_000_000L, "'06:00:00'")]
    [InlineData(15_000_000L, "'00:00:01.5'")]
    [InlineData(863_999_999_999L, "'23:59:59.9999999'")]
    public void SqlServer_time_literal_for_values_in_range(long ticks, string expected)
        => Assert.Equal(expected, SqlServerTypeMappingSource.Instance.GetMapping(typeof(TimeSpan)).GenerateSqlLiteral(new TimeSpan(ticks)));

    [Theory]
    [InlineData(864_000_000_000L)] // 24 h
    [InlineData(1_080_000_000_000L)] // 30 h
    [InlineData(-1L)]
    [InlineData(-37_230_000_000L)]
    public void SqlServer_time_literal_refuses_values_out_of_range(long ticks)
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SqlServerTypeMappingSource.Instance.GetMapping(typeof(TimeSpan)).GenerateSqlLiteral(new TimeSpan(ticks)));
        Assert.StartsWith("EF Micro:", error.Message);
        Assert.Contains("'time'", error.Message);
    }
}
