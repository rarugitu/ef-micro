namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>M-10: SQL text for members of an optional struct complex type.</summary>
public sealed class OptionalStructMemberSqlTests
{
    [Theory]
    [InlineData("PostgreSql", "WHERE NOT (\"q\".\"Opt_W\" IS NULL AND \"q\".\"Opt_H\" IS NULL) AND \"q\".\"Opt_W\" > 2")]
    [InlineData("SqlServer", "WHERE NOT ([q].[Opt_W] IS NULL AND [q].[Opt_H] IS NULL) AND [q].[Opt_W] > 2")]
    public void HasValue_tests_the_columns_and_Value_reads_them(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Where(n => n.Opt.HasValue && n.Opt.Value.W > 2).Select(n => n.Id).ToQueryString();

        Assert.Contains(expected, sql);
    }
}
