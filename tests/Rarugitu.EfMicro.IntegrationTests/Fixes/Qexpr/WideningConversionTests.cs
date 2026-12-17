namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>
/// M-1: properties stored through a built-in widening converter (byte/sbyte on PostgreSQL's smallint, ushort on int,
/// char on a one-character string) work in comparisons, arithmetic and aggregates, where C# inserts <c>(int)x</c>.
/// </summary>
public abstract class WideningConversionTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    [Fact]
    public async Task Comparisons_with_constants_and_parameters()
    {
        await using var db = Db();
        var limit = 17;
        var negative = -1;
        var grade = 'B';
        var (above, below) = (300, -5);

        Assert.Equal(Ids(ExpectedNums.Where(n => n.B > 16)), await IdsAsync(db.Nums.Where(n => n.B > 16)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.B == limit)), await IdsAsync(db.Nums.Where(n => n.B == limit)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.B > above || n.B < below)), await IdsAsync(db.Nums.Where(n => n.B > above || n.B < below)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.SB < negative)), await IdsAsync(db.Nums.Where(n => n.SB < negative)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.US >= 600)), await IdsAsync(db.Nums.Where(n => n.US >= 600)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.OptB == 1)), await IdsAsync(db.Nums.Where(n => n.OptB == 1)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.OptB != 1)), await IdsAsync(db.Nums.Where(n => n.OptB != 1)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.B > n.SB)), await IdsAsync(db.Nums.Where(n => n.B > n.SB)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.US > n.I)), await IdsAsync(db.Nums.Where(n => n.US > n.I)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.Grade == 'B')), await IdsAsync(db.Nums.Where(n => n.Grade == 'B')));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.Grade != grade)), await IdsAsync(db.Nums.Where(n => n.Grade != grade)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.Grade == 66)), await IdsAsync(db.Nums.Where(n => n.Grade == 66)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.Grade == 70000)), await IdsAsync(db.Nums.Where(n => n.Grade == 70000)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.Grade > 'B' && n.Grade <= 'D')), await IdsAsync(db.Nums.Where(n => n.Grade > 'B' && n.Grade <= 'D')));
    }

    [Fact]
    public async Task Arithmetic_and_code_points_in_projections()
    {
        await using var db = Db();

        var actual = await db.Nums.OrderBy(n => n.Id)
            .Select(n => new { A = n.B + n.SB, B = n.US * 2L, C = n.B - 1, D = (int)n.Grade, E = n.Grade - 'A', F = n.OptB + 1, G = (long)n.US })
            .ToListAsync(Ct);

        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new { A = n.B + n.SB, B = n.US * 2L, C = n.B - 1, D = (int)n.Grade, E = n.Grade - 'A', F = n.OptB + 1, G = (long)n.US })
            .ToList();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Aggregates_and_ordering()
    {
        await using var db = Db();

        Assert.Equal(ExpectedNums.Sum(n => n.B), await db.Nums.SumAsync(n => n.B, Ct));
        Assert.Equal(ExpectedNums.Sum(n => (long)n.US), await db.Nums.SumAsync(n => (long)n.US, Ct));
        Assert.Equal(ExpectedNums.Sum(n => n.OptB), await db.Nums.SumAsync(n => n.OptB, Ct));
        Assert.Equal(ExpectedNums.Average(n => n.SB), await db.Nums.AverageAsync(n => n.SB, Ct), 6);
        Assert.Equal(ExpectedNums.Max(n => n.B), await db.Nums.MaxAsync(n => n.B, Ct));
        Assert.Equal(ExpectedNums.Min(n => n.SB), await db.Nums.MinAsync(n => n.SB, Ct));
        Assert.Equal(
            ExpectedNums.OrderBy(n => n.US).ThenBy(n => n.Id).Select(n => n.Id).ToList(),
            await db.Nums.OrderBy(n => n.US).ThenBy(n => n.Id).Select(n => n.Id).ToListAsync(Ct));
        Assert.Equal(
            ExpectedNums.Where(n => new[] { 0, 17, 255 }.Contains(n.B)).Select(n => n.Id).ToList(),
            await db.Nums.Where(n => new[] { 0, 17, 255 }.Contains(n.B)).OrderBy(n => n.Id).Select(n => n.Id).ToListAsync(Ct));
    }

    private static List<int> Ids(IQueryable<QxNum> query) => query.Select(n => n.Id).OrderBy(i => i).ToList();

    private static Task<List<int>> IdsAsync(IQueryable<QxNum> query) => query.Select(n => n.Id).OrderBy(i => i).ToListAsync(Ct);
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class WideningConversionTests_PostgreSql(QexprPostgreSqlFixture fixture) : WideningConversionTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class WideningConversionTests_SqlServer(QexprSqlServerFixture fixture) : WideningConversionTests(fixture);
