namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>Q-6: <c>GetValueOrDefault()</c> uses a typed default literal for every mapped value type.</summary>
public abstract class GetValueOrDefaultTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    [Fact]
    public async Task Filters_on_the_default_of_every_mapped_type_match_null_rows()
    {
        await using var db = Db();

        Assert.Equal(Ids(ExpectedNums.Where(n => n.OptTier.GetValueOrDefault() == QxTier.Bronze)), await IdsAsync(db.Nums.Where(n => n.OptTier.GetValueOrDefault() == QxTier.Bronze)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.Day.GetValueOrDefault() == default)), await IdsAsync(db.Nums.Where(n => n.Day.GetValueOrDefault() == default)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.G.GetValueOrDefault() == Guid.Empty)), await IdsAsync(db.Nums.Where(n => n.G.GetValueOrDefault() == Guid.Empty)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.N.GetValueOrDefault() == 0)), await IdsAsync(db.Nums.Where(n => n.N.GetValueOrDefault() == 0)));
        Assert.Equal(Ids(ExpectedNums.Where(n => !n.P.GetValueOrDefault())), await IdsAsync(db.Nums.Where(n => !n.P.GetValueOrDefault())));
        Assert.Equal(
            Ids(ExpectedNums.Where(n => n.MaybeAt.GetValueOrDefault() < new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc))),
            await IdsAsync(db.Nums.Where(n => n.MaybeAt.GetValueOrDefault() < new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc))));
    }

    [Fact]
    public async Task Projected_defaults_are_never_null()
    {
        await using var db = Db();

        var actual = await db.Nums.OrderBy(n => n.Id)
            .Select(n => new { T = n.OptTier.GetValueOrDefault(), D = n.Day.GetValueOrDefault(), G = n.G.GetValueOrDefault(), B = n.OptB.GetValueOrDefault(), A = n.MaybeAt.GetValueOrDefault() })
            .ToListAsync(Ct);

        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new { T = n.OptTier.GetValueOrDefault(), D = n.Day.GetValueOrDefault(), G = n.G.GetValueOrDefault(), B = n.OptB.GetValueOrDefault(), A = n.MaybeAt.GetValueOrDefault() })
            .ToList();
        Assert.Equal(expected, actual);
    }

    /// <summary>SQL Server types COALESCE(tinyint, 0) as int: the fallback literal is cast to the column's type.</summary>
    [Fact]
    public async Task Narrow_number_defaults_and_fallbacks_read_as_their_type()
    {
        await using var db = Db();

        var actual = await db.Nums.OrderBy(n => n.Id)
            .Select(n => new
            {
                B = n.OptB.GetValueOrDefault(),
                S = n.OptS.GetValueOrDefault(),
                F = n.OptF.GetValueOrDefault(),
                B7 = n.OptB.GetValueOrDefault(7),
                S7 = n.OptS ?? 7,
                F7 = n.OptF ?? 0.5f,
                BC = n.OptB.HasValue ? n.OptB.Value : (byte)3,
                SC = n.OptS != null ? n.OptS.Value : (short)-1,
            })
            .ToListAsync(Ct);
        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new
            {
                B = n.OptB.GetValueOrDefault(),
                S = n.OptS.GetValueOrDefault(),
                F = n.OptF.GetValueOrDefault(),
                B7 = n.OptB.GetValueOrDefault(7),
                S7 = n.OptS ?? 7,
                F7 = n.OptF ?? 0.5f,
                BC = n.OptB.HasValue ? n.OptB.Value : (byte)3,
                SC = n.OptS != null ? n.OptS.Value : (short)-1,
            })
            .ToList();

        Assert.Equal(expected, actual);
    }

    private static List<int> Ids(IQueryable<QxNum> query) => query.Select(n => n.Id).OrderBy(i => i).ToList();

    private static Task<List<int>> IdsAsync(IQueryable<QxNum> query) => query.Select(n => n.Id).OrderBy(i => i).ToListAsync(Ct);
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class GetValueOrDefaultTests_PostgreSql(QexprPostgreSqlFixture fixture) : GetValueOrDefaultTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class GetValueOrDefaultTests_SqlServer(QexprSqlServerFixture fixture) : GetValueOrDefaultTests(fixture);
