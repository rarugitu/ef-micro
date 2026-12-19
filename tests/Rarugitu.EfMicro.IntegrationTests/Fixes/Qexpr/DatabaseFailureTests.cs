namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>
/// Q-11: expressions the translator accepted but the database rejected now translate correctly, or fail with the
/// standard translation error before reaching the database.
/// </summary>
public abstract class DatabaseFailureTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    [Fact]
    public async Task Lifted_boolean_and_or_follow_three_valued_logic()
    {
        await using var db = Db();

        Assert.Equal(Ids(ExpectedNums.Where(n => (n.P & n.Q) == true)), await IdsAsync(db.Nums.Where(n => (n.P & n.Q) == true)));
        Assert.Equal(Ids(ExpectedNums.Where(n => (n.P | n.Q) == false)), await IdsAsync(db.Nums.Where(n => (n.P | n.Q) == false)));
        Assert.Equal(Ids(ExpectedNums.Where(n => (n.P & n.Q) == null)), await IdsAsync(db.Nums.Where(n => (n.P & n.Q) == null)));
        Assert.Equal(Ids(ExpectedNums.Where(n => (n.P | n.Active) != true)), await IdsAsync(db.Nums.Where(n => (n.P | n.Active) != true)));

        var actual = await db.Nums.OrderBy(n => n.Id).Select(n => new { A = n.P & n.Q, O = n.P | n.Q, N = !(n.P & n.Q) }).ToListAsync(Ct);
        var expected = ExpectedNums.OrderBy(n => n.Id).Select(n => new { A = n.P & n.Q, O = n.P | n.Q, N = !(n.P & n.Q) }).ToList();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Min_and_max_of_booleans()
    {
        await using var db = Db();

        Assert.Equal(ExpectedNums.Max(n => n.Active), await db.Nums.MaxAsync(n => n.Active, Ct));
        Assert.Equal(ExpectedNums.Min(n => n.Active), await db.Nums.MinAsync(n => n.Active, Ct));
        Assert.Equal(ExpectedNums.Where(n => n.Active).Min(n => n.Active), await db.Nums.Where(n => n.Active).MinAsync(n => n.Active, Ct));
        Assert.Equal(ExpectedNums.Max(n => n.P), await db.Nums.MaxAsync(n => n.P, Ct));

        var groups = await db.Nums.GroupBy(n => n.I > 0).Select(g => new { g.Key, Max = g.Max(n => n.Active), Min = g.Min(n => n.P) }).OrderBy(g => g.Key).ToListAsync(Ct);
        var expected = ExpectedNums.GroupBy(n => n.I > 0).Select(g => new { g.Key, Max = g.Max(n => n.Active), Min = g.Min(n => n.P) }).OrderBy(g => g.Key).ToList();
        Assert.Equal(expected, groups);
    }

    [Fact]
    public async Task Min_and_max_of_guids_are_translation_errors()
    {
        await using var db = Db();

        var min = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Nums.MinAsync(n => n.G, Ct));
        var max = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Nums.GroupBy(n => n.I).Select(g => g.Max(n => n.G)).ToListAsync(Ct));

        Assert.Contains("could not be translated", min.Message);
        Assert.Contains("could not be translated", max.Message);
    }

    [Fact]
    public async Task Date_differences_in_total_units()
    {
        await using var db = Db();
        var now = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var actual = await db.Nums.Where(n => n.MaybeAt != null).OrderBy(n => n.Id)
            .Select(n => new { D = (n.At - n.MaybeAt!.Value).TotalDays, H = (now - n.At).TotalHours, M = (n.At - n.MaybeAt!.Value).TotalMinutes, S = n.Span.TotalSeconds, Ms = n.Span.TotalMilliseconds })
            .ToListAsync(Ct);
        var filtered = await IdsAsync(db.Nums.Where(n => (n.At - n.MaybeAt!.Value).TotalHours > 12));

        var expected = ExpectedNums.Where(n => n.MaybeAt != null).OrderBy(n => n.Id)
            .Select(n => new { D = (n.At - n.MaybeAt!.Value).TotalDays, H = (now - n.At).TotalHours, M = (n.At - n.MaybeAt!.Value).TotalMinutes, S = n.Span.TotalSeconds, Ms = n.Span.TotalMilliseconds })
            .ToList();
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].D, actual[i].D, 9);
            Assert.Equal(expected[i].H, actual[i].H, 9);
            Assert.Equal(expected[i].M, actual[i].M, 9);
            Assert.Equal(expected[i].S, actual[i].S, 9);
            Assert.Equal(expected[i].Ms, actual[i].Ms, 6);
        }

        Assert.Equal(Ids(ExpectedNums.Where(n => n.MaybeAt != null && (n.At - n.MaybeAt.Value).TotalHours > 12)), filtered);
    }

    [Fact]
    public async Task Date_and_time_arithmetic_with_time_spans()
    {
        await using var db = Db();
        var day = TimeSpan.FromDays(1);
        var limit = new DateTime(2024, 1, 11, 0, 0, 0, DateTimeKind.Utc);

        // SQL Server has no interval type: the arithmetic runs on the client, where that is allowed.
        var actual = await db.Nums.AllowClientEvaluation().OrderBy(n => n.Id)
            .Select(n => new { A = n.At + TimeSpan.FromDays(1), B = n.At - n.Span, C = n.MaybeAt - n.At, D = limit - n.At, E = n.Span + day })
            .ToListAsync(Ct);
        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new { A = n.At + TimeSpan.FromDays(1), B = n.At - n.Span, C = n.MaybeAt - n.At, D = limit - n.At, E = n.Span + day })
            .ToList();
        Assert.Equal(expected, actual);

        if (Fixture.IsSqlServer)
        {
            // Elsewhere they fail to translate instead of failing in the database.
            var add = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Nums.Where(n => n.At + day < limit).ToListAsync(Ct));
            var difference = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Nums.Where(n => n.At - n.MaybeAt > day).ToListAsync(Ct));
            var spans = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Nums.OrderBy(n => n.Span + n.Span).ToListAsync(Ct));
            Assert.Contains("AddDays", add.Message);
            Assert.Contains("TotalDays", difference.Message);
            Assert.Contains("could not be translated", spans.Message);
            return;
        }

        Assert.Equal(Ids(ExpectedNums.Where(n => n.At + day < limit)), await IdsAsync(db.Nums.Where(n => n.At + day < limit)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.At - n.Span < limit)), await IdsAsync(db.Nums.Where(n => n.At - n.Span < limit)));
        Assert.Equal(Ids(ExpectedNums.Where(n => n.At - n.MaybeAt > day)), await IdsAsync(db.Nums.Where(n => n.At - n.MaybeAt > day)));
        Assert.Equal(
            ExpectedNums.OrderBy(n => n.Span + n.Span).ThenBy(n => n.Id).Select(n => n.Id).ToList(),
            await db.Nums.OrderBy(n => n.Span + n.Span).ThenBy(n => n.Id).Select(n => n.Id).ToListAsync(Ct));
    }

    private static List<int> Ids(IQueryable<QxNum> query) => query.Select(n => n.Id).OrderBy(i => i).ToList();

    private static Task<List<int>> IdsAsync(IQueryable<QxNum> query) => query.Select(n => n.Id).OrderBy(i => i).ToListAsync(Ct);
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class DatabaseFailureTests_PostgreSql(QexprPostgreSqlFixture fixture) : DatabaseFailureTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class DatabaseFailureTests_SqlServer(QexprSqlServerFixture fixture) : DatabaseFailureTests(fixture);
