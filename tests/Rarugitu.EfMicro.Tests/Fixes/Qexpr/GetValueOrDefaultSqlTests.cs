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
    [InlineData("PostgreSql", "COALESCE(\"q\".\"Day\", DATE '-infinity')", "COALESCE(\"q\".\"G\", '00000000-0000-0000-0000-000000000000'::uuid)")]
    [InlineData("SqlServer", "COALESCE([q].[Day], '0001-01-01')", "COALESCE([q].[G], '00000000-0000-0000-0000-000000000000')")]
    public void Date_and_guid_defaults_are_typed_literals(string provider, string day, string guid)
    {
        using var db = QxuContext.Create(provider);

        // Defaults the translator adds are literals, not parameters (S-5).
        var sql = db.Nums.Select(n => new { D = n.Day.GetValueOrDefault(), G = n.G.GetValueOrDefault() }).ToQueryString();

        Assert.Contains(day, sql);
        Assert.Contains(guid, sql);
        Assert.DoesNotContain("@__", sql);
    }

    /// <summary>
    /// Npgsql sends MinValue/MaxValue as -infinity/infinity, so the PostgreSQL literals of these values (the DateTime
    /// default of GetValueOrDefault) are the same values.
    /// </summary>
    [Fact]
    public void PostgreSql_min_and_max_date_literals_are_infinities_like_npgsql_parameters()
    {
        var source = Rarugitu.EfMicro.PostgreSql.Storage.NpgsqlTypeMappingSource.Instance;

        Assert.Equal("DATE '-infinity'", source.GetMapping(typeof(DateOnly)).GenerateSqlLiteral(DateOnly.MinValue));
        Assert.Equal("DATE 'infinity'", source.GetMapping(typeof(DateOnly)).GenerateSqlLiteral(DateOnly.MaxValue));
        Assert.Equal("TIMESTAMPTZ '-infinity'", source.GetMapping(typeof(DateTime)).GenerateSqlLiteral(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)));
        Assert.Equal("TIMESTAMPTZ 'infinity'", source.GetMapping(typeof(DateTime)).GenerateSqlLiteral(DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc)));
        Assert.Equal("TIMESTAMPTZ '-infinity'", source.GetMapping(typeof(DateTimeOffset)).GenerateSqlLiteral(DateTimeOffset.MinValue));
        Assert.Equal("TIMESTAMPTZ 'infinity'", source.GetMapping(typeof(DateTimeOffset)).GenerateSqlLiteral(DateTimeOffset.MaxValue));
        Assert.Equal("DATE '2024-02-29'", source.GetMapping(typeof(DateOnly)).GenerateSqlLiteral(new DateOnly(2024, 2, 29)));

        using var db = QxuContext.Npgsql();
        Assert.Contains("COALESCE(\"q\".\"MaybeAt\", TIMESTAMPTZ '-infinity')", db.Nums.Select(n => n.MaybeAt.GetValueOrDefault()).ToQueryString());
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
