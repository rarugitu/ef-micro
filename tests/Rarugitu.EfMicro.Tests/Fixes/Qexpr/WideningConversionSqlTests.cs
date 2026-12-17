namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>M-1: comparisons of values stored through a built-in casting converter are made in the store type.</summary>
public sealed class WideningConversionSqlTests
{
    [Theory]
    [InlineData("PostgreSql", "\"q\".\"SB\" < @__i_0 AND \"q\".\"US\" >= 600 AND \"q\".\"Grade\" = @__0 AND \"q\".\"Grade\" <> @__g_1")]
    [InlineData("SqlServer", "[q].[SB] < @__i_0 AND [q].[US] >= 600 AND [q].[Grade] = @__0 AND [q].[Grade] <> @__g_1")]
    public void Comparisons_strip_the_widening_conversion(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);
        var i = 3;
        var g = 'B';

        var sql = db.Nums.Where(n => n.SB < i && n.US >= 600 && n.Grade == 'B' && n.Grade != g).ToQueryString();

        Assert.Contains(expected, sql);
    }

    [Fact]
    public void PostgreSql_compares_a_byte_in_its_smallint_column()
    {
        using var db = QxuContext.Npgsql();

        var sql = db.Nums.Where(n => n.B > 16).ToQueryString();

        Assert.Contains("WHERE \"q\".\"B\" > 16", sql);
    }

    [Theory]
    [InlineData("PostgreSql", "ascii(\"q\".\"Grade\") AS \"D\"", "CAST(\"q\".\"B\" AS integer) + CAST(\"q\".\"SB\" AS integer) AS \"A\"")]
    [InlineData("SqlServer", "UNICODE([q].[Grade]) AS [D]", "CAST([q].[B] AS int) + CAST([q].[SB] AS int) AS [A]")]
    public void Arithmetic_casts_and_chars_convert_to_their_code(string provider, string code, string sum)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => new { A = n.B + n.SB, D = (int)n.Grade }).ToQueryString();

        Assert.Contains(code, sql);
        Assert.Contains(sum, sql);
    }

    [Theory]
    [InlineData("PostgreSql", "ascii(\"q\".\"Grade\") = 70000", "\"q\".\"I\" = @__g_0_code")]
    [InlineData("SqlServer", "UNICODE([q].[Grade]) = 70000", "[q].[I] = @__g_0_code")]
    public void Codes_outside_the_char_range_and_numbers_compare_by_code(string provider, string outside, string parameter)
    {
        using var db = QxuContext.Create(provider);
        var g = 'B';

        var sql = db.Nums.Where(n => n.I == g || n.Grade == 70000).ToQueryString();

        Assert.Contains(outside, sql);
        Assert.Contains(parameter, sql);
    }
}
