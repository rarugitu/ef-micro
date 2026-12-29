using System.Linq.Expressions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>Runs queries over <see cref="QxCast"/> on the database and over the same rows in memory.</summary>
public abstract class CastTestBase(QexprFixture fixture) : QexprTestBase(fixture)
{
    /// <summary>Asserts that each predicate selects the rows of <see cref="CastSeed"/> it selects in memory.</summary>
    protected async Task SameRowsAsync(params Expression<Func<QxCast, bool>>[] predicates)
    {
        await using var db = Db();
        var failures = new List<string>();
        foreach (var predicate in predicates)
        {
            var expected = string.Join(",", CastSeed.Rows.AsQueryable().Where(predicate).Select(c => c.Id));
            string actual;
            try
            {
                actual = string.Join(",", await db.Casts.Where(predicate).OrderBy(c => c.Id).Select(c => c.Id).ToListAsync(Ct));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                actual = $"{e.GetType().Name}: {e.Message}";
            }

            if (actual != expected)
            {
                failures.Add($"{predicate.Body}: expected {expected}, got {actual}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>Asserts that the query returns what it returns over <see cref="CastSeed"/> in memory.</summary>
    protected async Task SameValuesAsync<T>(Func<IQueryable<QxCast>, IQueryable<T>> query)
    {
        await using var db = Db();
        Assert.Equal(query(CastSeed.Rows.AsQueryable()).ToList(), await query(db.Casts.OrderBy(c => c.Id)).ToListAsync(Ct));
    }
}
