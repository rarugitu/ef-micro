namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>Q-11: SQL text of expressions that used to fail in the database (SQL Server forms checked here, run in CI).</summary>
public sealed class DatabaseFailureSqlTests
{
    [Theory]
    [InlineData("PostgreSql", "SELECT \"q\".\"P\" AND \"q\".\"Q\" AS \"A\"")]
    [InlineData("SqlServer", "WHEN [q].[P] = CAST(1 AS bit) AND [q].[Q] = CAST(1 AS bit) THEN CAST(1 AS bit)\n    WHEN NOT ([q].[P] = CAST(1 AS bit) AND [q].[Q] = CAST(1 AS bit)) THEN CAST(0 AS bit)\nEND AS [A]")]
    public void Lifted_boolean_and_is_a_three_valued_and(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => new { A = n.P & n.Q }).ToQueryString();

        Assert.Contains(expected, sql);
    }

    [Theory]
    [InlineData("PostgreSql", "bool_or(\"q0\".\"Active\")", "bool_and(\"q\".\"P\")")]
    [InlineData("SqlServer", "CAST(MAX(CAST([q0].[Active] AS tinyint)) AS bit)", "CAST(MIN(CAST([q].[P] AS tinyint)) AS bit)")]
    public void Boolean_min_and_max(string provider, string max, string min)
    {
        using var db = QxuContext.Create(provider);

        var maxSql = db.Nums.Select(n => new { M = db.Nums.Where(x => x.Id != n.Id).Max(x => x.Active) }).ToQueryString();
        var minSql = db.Nums.GroupBy(n => n.I).Select(g => new { g.Key, M = g.Min(x => x.P) }).ToQueryString();

        Assert.Contains(max, maxSql);
        Assert.Contains(min, minSql);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Guid_min_and_max_are_translation_errors(string provider)
    {
        using var db = QxuContext.Create(provider);

        var error = Assert.Throws<InvalidOperationException>(() => db.Nums.GroupBy(n => n.I).Select(g => new { g.Key, M = g.Max(x => x.G) }).ToQueryString());

        Assert.Contains("could not be translated", error.Message);
        Assert.Contains("'Max' of 'Guid' values", error.Message);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void The_remainder_of_floating_point_numbers_is_a_translation_error(string provider)
    {
        using var db = QxuContext.Create(provider);

        var inWhere = Assert.Throws<InvalidOperationException>(() => db.Nums.Where(n => n.Dbl % 2 == 1).ToQueryString());
        var inSelect = Assert.Throws<InvalidOperationException>(() => db.Nums.Select(n => n.OptF % 2).ToQueryString());

        Assert.Contains("x - y * Math.Truncate(x / y)", inWhere.Message);
        Assert.Contains("could not be translated", inSelect.Message);
        Assert.Contains("%", db.Nums.Where(n => n.Dec % 2 == 1).ToQueryString());
    }

    [Theory]
    [InlineData("PostgreSql", "date_part('epoch', \"q\".\"At\" - \"q\".\"MaybeAt\") / 86400", "date_part('epoch', \"q\".\"Span\") * 1000")]
    [InlineData("SqlServer", "CAST(DATEDIFF_BIG(microsecond, [q].[MaybeAt], [q].[At]) AS float) / 1000000E0 / 86400E0", "CAST(DATEDIFF_BIG(microsecond, '00:00:00', [q].[Span]) AS float) / 1000000E0 * 1000E0")]
    public void Total_units_of_date_differences_and_time_spans(string provider, string days, string milliseconds)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => new { D = (n.At - n.MaybeAt!.Value).TotalDays, Ms = n.Span.TotalMilliseconds }).ToQueryString();

        Assert.Contains(days, sql);
        Assert.Contains(milliseconds, sql);
        Assert.DoesNotContain("@__", sql); // 'epoch' and '00:00:00' are literals (S-5)
    }

    [Fact]
    public void PostgreSql_adds_time_spans_as_intervals()
    {
        using var db = QxuContext.Npgsql();
        var day = TimeSpan.FromDays(1);

        var sql = db.Nums.Where(n => n.At + day > n.At - n.Span).ToQueryString();

        Assert.Contains("-- @__day_0='1.00:00:00'", sql);
        Assert.Contains("WHERE ((\"q\".\"At\" AT TIME ZONE 'UTC' + @__day_0) AT TIME ZONE 'UTC') > ((\"q\".\"At\" AT TIME ZONE 'UTC' - \"q\".\"Span\") AT TIME ZONE 'UTC')", sql);
    }

    [Fact]
    public void SqlServer_rejects_interval_arithmetic_outside_the_projection()
    {
        using var db = QxuContext.SqlServer();
        var day = TimeSpan.FromDays(1);

        var add = Assert.Throws<InvalidOperationException>(() => db.Nums.Where(n => n.At + day > n.At).ToQueryString());
        var difference = Assert.Throws<InvalidOperationException>(() => db.Nums.Where(n => n.At - n.At > day).ToQueryString());

        Assert.Contains("has no interval type", add.Message);
        Assert.Contains("AddDays", add.Message);
        Assert.Contains("TotalDays", difference.Message);
    }

    [Fact]
    public void SqlServer_aggregates_a_subquery_from_a_derived_table()
    {
        using var db = QxuContext.SqlServer();

        var sql = db.Docs.Select(d => new { S = db.Docs.Where(x => x.Id != d.Id).Sum(x => x.Refs.Count) }).ToQueryString();

        Assert.Contains("SELECT COALESCE(SUM([q2].[c]), 0)\n    FROM (\n        SELECT (\n            SELECT COUNT(*)", sql);
    }

    [Fact]
    public void SqlServer_groups_by_a_subquery_from_a_derived_table_and_rejects_subqueries_in_group_aggregates()
    {
        using var db = QxuContext.SqlServer();

        var sql = db.Docs.GroupBy(d => d.Refs.Count).Select(g => g.Key).ToQueryString();
        var aggregate = Assert.Throws<InvalidOperationException>(() => db.Docs.GroupBy(d => d.IsDeleted).Select(g => new { g.Key, S = g.Sum(x => x.Refs.Count) }).ToQueryString());

        Assert.Matches(@"FROM \(\s+SELECT [\s\S]*SELECT COUNT\(\*\)[\s\S]*\) AS \[(\w+)\]\s+GROUP BY \[\1\]\.\[\w+\]$", sql);
        Assert.Contains("cannot apply 'Sum' to a value computed by a subquery", aggregate.Message);
    }

    [Fact]
    public void PostgreSql_keeps_subqueries_in_group_keys_and_aggregates()
    {
        using var db = QxuContext.Npgsql();

        var sql = db.Docs.GroupBy(d => d.Refs.Count).Select(g => new { g.Key, S = g.Sum(x => x.Refs.Count) }).ToQueryString();

        Assert.Contains("GROUP BY (", sql);
        Assert.Contains("SUM((", sql);
    }
}
