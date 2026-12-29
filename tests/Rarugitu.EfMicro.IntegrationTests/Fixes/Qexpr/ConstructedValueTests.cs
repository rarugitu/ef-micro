namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>Members of values that the query constructs.</summary>
public abstract class ConstructedValueTests(QexprFixture fixture) : CastTestBase(fixture)
{
    private sealed record Positional(string? Note, int Number);

    [Fact]
    public async Task Members_of_a_constructed_TimeSpan_are_a_translation_error()
    {
        // new TimeSpan(0, 70, 0).Minutes is 10: the constructor's arguments are not its parts.
        await using var db = Db();
#pragma warning disable EFM1012 // the error at run time is what is tested
        IQueryable<int>[] queries =
        [
            db.Casts.Select(c => new TimeSpan(0, c.Id * 50, 0).Minutes),
            db.Casts.Where(c => new TimeSpan(0, c.Id * 50, 0).Minutes > 45).Select(c => c.Id),
            db.Casts.OrderBy(c => new TimeSpan(c.Id, 0, 0).Hours).Select(c => c.Id),
            db.Casts.Select(c => (int)new TimeSpan(0, c.Id * 50, 0).TotalMinutes),
            db.Casts.Where(c => new TimeSpan(0, c.Id * 50, 0).TotalMinutes > 45).Select(c => c.Id),
        ];
#pragma warning restore EFM1012
        foreach (var query in queries)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => query.ToListAsync(Ct));
            Assert.Contains("could not be translated to SQL by EF Micro", error.Message);
            Assert.Contains("TimeSpan", error.Message);
        }
    }

    [Fact]
    public async Task Members_of_a_constructed_TimeSpan_are_computed_by_allowed_client_code()
    {
        await using var db = Db();

        Assert.Equal(
            CastSeed.Rows.Select(c => new { M = new TimeSpan(0, c.Id * 50, 0).Minutes, T = new TimeSpan(0, c.Id * 50, 0).TotalMinutes }).ToList(),
            await db.Casts.AllowClientEvaluation().OrderBy(c => c.Id).Select(c => new { M = new TimeSpan(0, c.Id * 50, 0).Minutes, T = new TimeSpan(0, c.Id * 50, 0).TotalMinutes }).ToListAsync(Ct));
    }

    [Fact]
    public async Task Members_of_a_positional_record_are_its_arguments()
    {
        await SameValuesAsync(q => q.Select(c => new Positional(c.Note, c.Rank + 1)).Where(p => p.Number > 2 && p.Note != null).Select(p => p.Note));
    }
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class ConstructedValueTests_PostgreSql(QexprPostgreSqlFixture fixture) : ConstructedValueTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class ConstructedValueTests_SqlServer(QexprSqlServerFixture fixture) : ConstructedValueTests(fixture);
