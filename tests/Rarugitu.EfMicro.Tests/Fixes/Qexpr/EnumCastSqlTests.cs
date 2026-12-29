namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>Comparisons of enums read the column without a cast, so an index on it is used.</summary>
public sealed class EnumCastSqlTests
{
    [Theory]
    [InlineData("PostgreSql", "\"q\"")]
    [InlineData("SqlServer", "[q]")]
    public void Comparisons_do_not_cast_the_column(string provider, string alias)
    {
        using var db = QxuContext.Create(provider);
        var (tier, number, big) = (QxuTier.Gold, 2, 4294967297L);
        int? optional = 2;
        string Column(string name) => alias + "." + (provider == "SqlServer" ? $"[{name}]" : $"\"{name}\"");
        string Where(System.Linq.Expressions.Expression<Func<QxuNum, bool>> predicate) => db.Nums.Where(predicate).Select(n => n.Id).ToQueryString().ReplaceLineEndings("\n").Split("WHERE ")[1];

        Assert.Equal($"{Column("Tier")} = 2", Where(n => n.Tier == QxuTier.Gold));
        Assert.Equal($"{Column("Tier")} = @__tier_0", Where(n => n.Tier == tier));
        Assert.Equal($"{Column("Tier")} > 1", Where(n => (int)n.Tier > 1));
        Assert.Equal($"{Column("Tier")} = @__number_0", Where(n => (int)n.Tier == number));
        Assert.StartsWith($"{Column("TextTier")} = @__optional_0", Where(n => (int)n.TextTier == optional));
        Assert.Equal($"{Column("Tier")} < @__big_0", Where(n => (long)n.Tier < big));
        Assert.Equal($"{Column("Tier")} = {Column("I")}", Where(n => (int)n.Tier == n.I));
        Assert.Equal($"{Column("I")} = 2", Where(n => (QxuTier)n.I == QxuTier.Gold));
        Assert.Equal($"{Column("I")} = {Column("Tier")}", Where(n => (QxuTier)n.I == n.Tier));
        Assert.DoesNotContain("CAST(" + alias, Where(n => (n.Flags & QxuFlags.Red) != 0));
    }
}
