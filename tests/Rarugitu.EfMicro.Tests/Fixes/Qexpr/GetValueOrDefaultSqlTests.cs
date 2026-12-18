using System.ComponentModel.DataAnnotations.Schema;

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

    [Theory]
    [InlineData("PostgreSql", "COALESCE(\"q\".\"OptB\", CAST(0 AS smallint)) AS \"B\", COALESCE(\"q\".\"OptS\", CAST(0 AS smallint)) AS \"S\", COALESCE(\"q\".\"OptF\", CAST(0 AS real)) AS \"F\", COALESCE(\"q\".\"OptB\", CAST(7 AS smallint)) AS \"B7\", COALESCE(\"q\".\"OptS\", CAST(7 AS smallint)) AS \"S7\", COALESCE(\"q\".\"OptF\", CAST(0.5 AS real)) AS \"F7\", COALESCE(\"q\".\"N\", 0) AS \"N\"")]
    [InlineData("SqlServer", "COALESCE([q].[OptB], CAST(0 AS tinyint)) AS [B], COALESCE([q].[OptS], CAST(0 AS smallint)) AS [S], COALESCE([q].[OptF], CAST(0 AS real)) AS [F], COALESCE([q].[OptB], CAST(7 AS tinyint)) AS [B7], COALESCE([q].[OptS], CAST(7 AS smallint)) AS [S7], COALESCE([q].[OptF], CAST(0.5 AS real)) AS [F7], COALESCE([q].[N], 0) AS [N]")]
    public void Narrow_number_fallbacks_are_cast_to_the_column_type(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => new
        {
            B = n.OptB.GetValueOrDefault(),
            S = n.OptS.GetValueOrDefault(),
            F = n.OptF.GetValueOrDefault(),
            B7 = n.OptB.GetValueOrDefault(7),
            S7 = n.OptS ?? 7,
            F7 = n.OptF ?? 0.5f,
            N = n.N.GetValueOrDefault(),
        }).ToQueryString();

        Assert.Contains(expected, sql);
    }

    [Theory]
    [InlineData("PostgreSql", "ELSE CAST(0 AS smallint)\nEND AS \"B\"")]
    [InlineData("SqlServer", "ELSE CAST(0 AS tinyint)\nEND AS [B]")]
    public void Narrow_number_literals_in_a_conditional_are_cast_to_the_column_type(string provider, string expected)
    {
        using var db = QxuContext.Create(provider);

        var sql = db.Nums.Select(n => new { B = n.OptB.HasValue ? n.OptB.Value : (byte)0 }).ToQueryString();

        Assert.Contains(expected, sql);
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

    [Fact]
    public void A_timestamp_column_that_takes_no_utc_value_has_a_default_too()
    {
        using var db = new StampDb(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);

        Assert.Contains("COALESCE(\"s\".\"At\", TIMESTAMP '-infinity')", db.Stamps.Select(s => s.At.GetValueOrDefault()).ToQueryString());
    }

    private sealed class StampDb(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Stamp> Stamps { get; set; } = null!;
    }

    public sealed class Stamp
    {
        public int Id { get; set; }

        [Column(TypeName = "timestamp without time zone")]
        public DateTime? At { get; set; }
    }
}
