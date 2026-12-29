namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>Q-12: SQL text of translations that now give C#'s results (SQL Server forms checked here, run in CI).</summary>
public sealed class CSharpResultSqlTests
{
    [Theory]
    [InlineData("PostgreSql", "CASE \"q\".\"Tier\"\n    WHEN 0 THEN 'Bronze'\n    WHEN 1 THEN 'Silver'\n    WHEN 2 THEN 'Gold'\n    ELSE CAST(\"q\".\"Tier\" AS text)\nEND", "WHEN \"q\".\"Active\" THEN 'True'\n    ELSE 'False'")]
    [InlineData("SqlServer", "CASE [q].[Tier]\n    WHEN 0 THEN N'Bronze'\n    WHEN 1 THEN N'Silver'\n    WHEN 2 THEN N'Gold'\n    ELSE CAST([q].[Tier] AS nvarchar(max))\nEND", "WHEN [q].[Active] = CAST(1 AS bit) THEN N'True'\n    ELSE N'False'")]
    public void Enums_and_booleans_concatenate_by_name(string provider, string tier, string active)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => new { A = n.Name + n.Tier, B = n.Active.ToString() }).ToQueryString();

        Assert.Contains(tier, sql);
        Assert.Contains(active, sql);
        Assert.DoesNotContain("@__", sql); // names the translator writes are literals (S-5)
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Flags_enum_names_are_translation_errors(string provider)
    {
        using var db = QxuContext.Create(provider);

        var error = Assert.Throws<InvalidOperationException>(() => db.Nums.Where(n => (n.Name + n.Flags).Length > 3).ToQueryString());

        Assert.Contains("[Flags] enum 'QxuFlags'", error.Message);
    }

    [Theory]
    [InlineData("PostgreSql", "chr(\"q\".\"Id\" + 64) AS \"C\"", "CAST(trunc(\"q\".\"Dec\") AS integer) AS \"T\"")]
    [InlineData("SqlServer", "NCHAR([q].[Id] + 64) AS [C]", "CAST([q].[Dec] AS int) AS [T]")]
    public void Chars_from_codes_and_truncating_casts(string provider, string chars, string truncation)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => new { C = (char)(n.Id + 64), T = (int)n.Dec }).ToQueryString();

        Assert.Contains(chars, sql);
        Assert.Contains(truncation, sql);
    }

    [Theory]
    [InlineData("PostgreSql", "WHEN ABS(\"q\".\"Dec\" - trunc(\"q\".\"Dec\")) = 0.5 THEN 2.0 * round(\"q\".\"Dec\" / 2.0)\n    ELSE round(\"q\".\"Dec\")")]
    [InlineData("SqlServer", "WHEN ABS([q].[Dec] - ROUND([q].[Dec], 0, 1)) = 0.5 THEN 2.0 * ROUND(([q].[Dec] / 2.0) + 0.0, 0)\n    ELSE ROUND([q].[Dec] + 0.0, 0)")]
    public void Convert_to_integer_rounds_half_to_even(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => Convert.ToInt32(n.Dec)).ToQueryString();

        Assert.Contains(expected, sql);
        Assert.DoesNotContain("@__", sql); // the rounding rule's numbers are literals (S-5)
    }

    [Theory]
    [InlineData("PostgreSql", "COUNT(DISTINCT \"q\".\"Note\")::int + MAX(CASE\n    WHEN \"q\".\"Note\" IS NULL THEN 1\n    ELSE 0\nEND)")]
    [InlineData("SqlServer", "COUNT(DISTINCT [q].[Note]) + MAX(CASE\n    WHEN [q].[Note] IS NULL THEN 1\n    ELSE 0\nEND)")]
    public void Distinct_count_in_a_group_counts_null(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.GroupBy(n => n.Active).Select(g => new { g.Key, C = g.Select(x => x.Note).Distinct().Count() }).ToQueryString();

        Assert.Contains(expected, sql);
    }

    [Fact]
    public void SqlServer_IndexOf_an_empty_parameter_is_zero()
    {
        using var db = QxuContext.SqlServer();
        var value = "";

        var sql = db.Nums.Select(n => n.Name.IndexOf(value)).ToQueryString();

        // CHARINDEX over nvarchar(max) is bigint: cast back to int, the type read.
        Assert.Contains("DATALENGTH(@__value_0) = 0 THEN 0\n    ELSE CAST(CHARINDEX(@__value_0, [q].[Name]) AS int) - 1", sql);
    }
}
