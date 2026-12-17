namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

/// <summary>Q-7: Min, Max and ordering on an enum stored as text are rejected (PRD §11), like ordering comparisons.</summary>
public sealed class TextEnumOrderingTests
{
    public static TheoryData<string, string> Queries => new()
    {
        { "PostgreSql", "OrderBy" }, { "PostgreSql", "OrderByDescending" }, { "PostgreSql", "ThenBy" }, { "PostgreSql", "ThenByDescending" },
        { "PostgreSql", "Min" }, { "PostgreSql", "Max" }, { "PostgreSql", "AnonymousKey" }, { "PostgreSql", "GroupOrderBy" },
        { "SqlServer", "OrderBy" }, { "SqlServer", "ThenByDescending" }, { "SqlServer", "Max" }, { "SqlServer", "GroupOrderBy" },
    };

    [Theory]
    [MemberData(nameof(Queries))]
    public void Ordering_an_enum_stored_as_text_is_a_translation_error(string provider, string query)
    {
        using var db = QxuContext.Create(provider);

        var error = Assert.Throws<InvalidOperationException>(() => query switch
        {
            "OrderBy" => db.Nums.OrderBy(n => n.TextTier).ToQueryString(),
            "OrderByDescending" => db.Nums.OrderByDescending(n => n.TextTier).ToQueryString(),
            "ThenBy" => db.Nums.OrderBy(n => n.Id).ThenBy(n => n.TextTier).ToQueryString(),
            "ThenByDescending" => db.Nums.OrderBy(n => n.Id).ThenByDescending(n => n.TextTier).ToQueryString(),
            "Min" => db.Nums.Min(n => n.TextTier).ToString(),
            "Max" => db.Nums.Max(n => n.TextTier).ToString(),
            "GroupOrderBy" => db.Nums.GroupBy(n => n.I).OrderBy(g => g.Max(x => x.TextTier)).Select(g => g.Key).ToQueryString(),
            _ => db.Nums.OrderBy(n => new { n.I, n.TextTier }).ToQueryString(),
        });

        Assert.Contains("could not be translated", error.Message);
        Assert.Contains("enum is stored as text", error.Message);
    }

    /// <summary>In a projection, a group aggregate has no client fallback: the error says why.</summary>
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Projected_group_aggregates_of_an_enum_stored_as_text_are_translation_errors(string provider)
    {
        using var db = QxuContext.Create(provider);

        var group = Assert.Throws<InvalidOperationException>(() => db.Nums.GroupBy(n => n.I).Select(g => new { g.Key, M = g.Max(x => x.TextTier) }).ToQueryString());
        var subquery = Assert.Throws<InvalidOperationException>(() => db.Nums.Select(n => new { M = db.Nums.Where(x => x.Id != n.Id).Min(x => x.TextTier) }).ToQueryString());

        Assert.Contains("could not be translated", group.Message);
        Assert.Contains("enum is stored as text", group.Message);
        Assert.Contains("could not be translated", subquery.Message);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public void Enums_stored_as_numbers_and_enum_names_still_order(string provider)
    {
        using var db = QxuContext.Create(provider);

        _ = db.Nums.OrderBy(n => n.Tier).ThenBy(n => n.TextTier == QxuTier.Gold ? 0 : 1).ToQueryString();
        _ = db.Nums.Select(n => new { M = db.Nums.Where(x => x.Id != n.Id).Max(x => x.Tier) }).ToQueryString();
    }
}
