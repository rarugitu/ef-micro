namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>Q-12: translations whose results differed from C# without an error.</summary>
public abstract class CSharpResultTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    [Fact]
    public async Task Enums_and_booleans_convert_to_text_like_CSharp()
    {
        await using var db = Db();

        var actual = await db.Nums.OrderBy(n => n.Id)
            .Select(n => new
            {
                A = n.Name + n.Tier,
                B = n.Name + n.TextTier,
                C = n.Name + n.OptTier,
                D = n.Name + n.Active,
                E = n.Name + n.P,
                F = n.Tier.ToString(),
                G = n.Active.ToString(),
                H = n.TextTier.ToString(),
                I = n.Name + '!',
            })
            .ToListAsync(Ct);
        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new
            {
                A = n.Name + n.Tier,
                B = n.Name + n.TextTier,
                C = n.Name + n.OptTier,
                D = n.Name + n.Active,
                E = n.Name + n.P,
                F = n.Tier.ToString(),
                G = n.Active.ToString(),
                H = n.TextTier.ToString(),
                I = n.Name + '!',
            })
            .ToList();

        Assert.Equal(expected, actual);
        Assert.Equal(Ids(ExpectedNums.Where(n => n.Active.ToString() == "True")), await IdsAsync(db.Nums.Where(n => n.Active.ToString() == "True")));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.Tier.ToString() == "Gold")), await IdsAsync(db.Nums.Where(n => n.Tier.ToString() == "Gold")));
        Assert.Equal(Ids(ExpectedNums.Where(n => (n.Name + n.OptTier).EndsWith("Silver"))), await IdsAsync(db.Nums.Where(n => (n.Name + n.OptTier).EndsWith("Silver"))));
    }

    [Fact]
    public async Task Flags_enums_are_converted_to_text_only_on_the_client()
    {
        await using var db = Db();

        var projected = await db.Nums.AllowClientEvaluation().OrderBy(n => n.Id).Select(n => n.Name + n.Flags).ToListAsync(Ct);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Nums.Where(n => n.Flags.ToString() == "Red").ToListAsync(Ct));

        Assert.Equal(ExpectedNums.OrderBy(n => n.Id).Select(n => n.Name + n.Flags).ToList(), projected);
        Assert.Contains("could not be translated", error.Message);
    }

    [Fact]
    public async Task Numbers_convert_to_chars_by_code()
    {
        await using var db = Db();

        var actual = await db.Nums.OrderBy(n => n.Id).Select(n => (char)(n.Id + 64)).ToListAsync(Ct);
        var filtered = await IdsAsync(db.Nums.Where(n => (char)(n.Id + 64) == n.Grade));

        Assert.Equal(ExpectedNums.OrderBy(n => n.Id).Select(n => (char)(n.Id + 64)).ToList(), actual);
        Assert.Equal(Ids(ExpectedNums.Where(n => (char)(n.Id + 64) == n.Grade)), filtered);
    }

    [Fact]
    public async Task Distinct_counts_in_groups_count_null_as_a_value()
    {
        await using var db = Db();

        var actual = await db.Nums.GroupBy(n => n.Active)
            .Select(g => new { g.Key, C = g.Select(x => x.Note).Distinct().Count(), W = g.Where(x => x.I > 0).Select(x => x.Note).Distinct().Count(), N = g.Select(x => x.N).Distinct().LongCount() })
            .OrderBy(g => g.Key)
            .ToListAsync(Ct);
        var expected = ExpectedNums.GroupBy(n => n.Active)
            .Select(g => new { g.Key, C = g.Select(x => x.Note).Distinct().Count(), W = g.Where(x => x.I > 0).Select(x => x.Note).Distinct().Count(), N = g.Select(x => x.N).Distinct().LongCount() })
            .OrderBy(g => g.Key)
            .ToList();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Casts_to_integers_truncate_and_Convert_rounds_half_to_even()
    {
        await using var db = Db();

        var actual = await db.Nums.OrderBy(n => n.Id)
            .Select(n => new { A = (int)n.Dec, B = (long)n.Dec, C = (int)n.Dbl, D = (short)n.Dbl, E = Convert.ToInt32(n.Dec), F = Convert.ToInt32(n.Dbl), G = Convert.ToInt64(n.Dec) })
            .ToListAsync(Ct);
        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new { A = (int)n.Dec, B = (long)n.Dec, C = (int)n.Dbl, D = (short)n.Dbl, E = Convert.ToInt32(n.Dec), F = Convert.ToInt32(n.Dbl), G = Convert.ToInt64(n.Dec) })
            .ToList();

        Assert.Equal(expected, actual);
        Assert.Equal(Ids(ExpectedNums.Where(n => (int)n.Dec == 0)), await IdsAsync(db.Nums.Where(n => (int)n.Dec == 0)));
    }

    [Fact]
    public async Task IndexOf_an_empty_parameter_is_zero()
    {
        await using var db = Db();
        var empty = "";
        var x = "x";

        var actual = await db.Nums.OrderBy(n => n.Id).Select(n => new { E = n.Name.IndexOf(empty), X = n.Name.IndexOf(x), N = n.Name.IndexOf(n.Name.Substring(0, 0)) }).ToListAsync(Ct);

        Assert.Equal(ExpectedNums.OrderBy(n => n.Id).Select(n => new { E = n.Name.IndexOf(empty), X = n.Name.IndexOf(x), N = 0 }).ToList(), actual);
    }

    private static List<int> Ids(IQueryable<QxNum> query) => query.Select(n => n.Id).OrderBy(i => i).ToList();

    private static Task<List<int>> IdsAsync(IQueryable<QxNum> query) => query.Select(n => n.Id).OrderBy(i => i).ToListAsync(Ct);
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class CSharpResultTests_PostgreSql(QexprPostgreSqlFixture fixture) : CSharpResultTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class CSharpResultTests_SqlServer(QexprSqlServerFixture fixture) : CSharpResultTests(fixture);
