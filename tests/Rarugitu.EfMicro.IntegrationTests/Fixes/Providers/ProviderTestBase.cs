using System.Linq.Expressions;
using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>Compares expressions run by the database with the same expressions run by .NET over the loaded rows.</summary>
public abstract class ProviderTestBase(TypesFixture fixture)
{
    protected TypesFixture Fixture { get; } = fixture;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected PvDb Db() => new(Fixture.Options<PvDb>());

    protected Task SameAsync<TResult>(Expression<Func<PvRow, TResult>> selector) => WithRowsAsync(q => SameAsync(q, r => r.Id, selector));

    protected Task SameIdsAsync(Expression<Func<PvRow, bool>> predicate) => WithRowsAsync(q => SameIdsAsync(q, r => r.Id, predicate));

    protected async Task SameSqlRowAsync<TResult>(Expression<Func<PvSqlRow, TResult>> selector)
    {
        await using var db = new PvSqlDb(Fixture.Options<PvSqlDb>());
        await SameAsync(db.PvSqlRows, r => r.Id, selector);
    }

    /// <summary>The projection of every row is what .NET computes from the row.</summary>
    protected static async Task SameAsync<TRow, TResult>(IQueryable<TRow> rows, Expression<Func<TRow, int>> id, Expression<Func<TRow, TResult>> selector)
        where TRow : class
    {
        var expected = (await rows.OrderBy(id).ToListAsync(Ct)).Select(selector.Compile()).ToList();

        Assert.Equal(expected, await rows.OrderBy(id).Select(selector).ToListAsync(Ct));
    }

    /// <summary>The predicate matches the rows it matches in .NET.</summary>
    protected static async Task SameIdsAsync<TRow>(IQueryable<TRow> rows, Expression<Func<TRow, int>> id, Expression<Func<TRow, bool>> predicate)
        where TRow : class
    {
        var expected = (await rows.OrderBy(id).ToListAsync(Ct)).Where(predicate.Compile()).Select(id.Compile()).ToList();

        Assert.Equal(expected, await rows.Where(predicate).OrderBy(id).Select(id).ToListAsync(Ct));
    }

    private async Task WithRowsAsync(Func<IQueryable<PvRow>, Task> check)
    {
        await using var db = Db();
        await check(db.PvRows);
    }
}
