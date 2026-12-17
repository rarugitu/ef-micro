namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>Q-6: <c>GetValueOrDefault()</c> renders a typed default literal through the column's mapping, never NULL.</summary>
public sealed class GetValueOrDefaultSqlTests
{
    [Theory]
    [InlineData("PostgreSql", "COALESCE(\"q\".\"OptTier\", 0)")]
    [InlineData("SqlServer", "COALESCE([q].[OptTier], 0)")]
    public void Enum_default_is_the_zero_value(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Where(n => n.OptTier.GetValueOrDefault() == QxuTier.Bronze).ToQueryString();

        Assert.Contains(expected, sql);
        Assert.DoesNotContain(", NULL)", sql);
    }

    [Theory]
    [InlineData("PostgreSql", "COALESCE(\"q\".\"Day\", DATE '0001-01-01')", "COALESCE(\"q\".\"G\", '00000000-0000-0000-0000-000000000000'::uuid)")]
    [InlineData("SqlServer", "COALESCE([q].[Day], '0001-01-01')", "COALESCE([q].[G], '00000000-0000-0000-0000-000000000000')")]
    public void Date_and_guid_defaults_are_typed_literals(string provider, string day, string guid)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => new { D = n.Day.GetValueOrDefault(), G = n.G.GetValueOrDefault() }).ToQueryString();

        Assert.Contains(day, sql);
        Assert.Contains(guid, sql);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void A_default_that_cannot_be_written_is_a_translation_error(string provider)
    {
        using var db = QxuContext.Create(provider);

        // default(char) is '\0', which text columns cannot hold.
        var error = Assert.Throws<InvalidOperationException>(() => db.Nums.Where(n => ((char?)n.Grade).GetValueOrDefault() == 'A').ToQueryString());

        Assert.Contains("could not be translated", error.Message);
        Assert.Contains("GetValueOrDefault(value)", error.Message);
    }
}
