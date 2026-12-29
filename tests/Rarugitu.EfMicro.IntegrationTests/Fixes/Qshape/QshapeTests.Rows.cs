namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// Queries written once and run over the database and over the seed rows (QsShapes) in memory.
public abstract partial class QshapeTests
{
    /// <summary>The tables of the second domain: of a context, or the seed rows.</summary>
    protected sealed record Rows(
        IQueryable<QsItem> Items,
        IQueryable<QsPart> Parts,
        IQueryable<QsPage> Pages,
        IQueryable<QsTwin> Twins,
        IQueryable<QsStored> Stored)
    {
        public static readonly Rows InMemory = new(
            QsShapes.Items.AsQueryable(), QsShapes.Parts.AsQueryable(), QsShapes.Pages.AsQueryable(), QsShapes.Twins.AsQueryable(), QsShapes.Stored.AsQueryable());

        public static Rows Of(QsDb db) => new(db.QsItems, db.QsParts, db.QsPages, db.QsTwins, db.QsStored);
    }

    protected async Task AssertSameAsLinqAsync<T>(Func<Rows, IQueryable<T>> query)
    {
        await using var db = Fixture.Create();
        AssertSameRows(query(Rows.InMemory).ToList(), await query(Rows.Of(db)).ToListAsync(Ct));
    }

    protected async Task AssertSameAsLinqAsync<T>(Func<Rows, IQueryable<T>> query, bool split)
        where T : class
    {
        await using var db = Fixture.Create();
        AssertSameRows(query(Rows.InMemory).ToList(), await Mode(query(Rows.Of(db)), split).ToListAsync(Ct));
    }

    protected async Task AssertUntranslatableAsync<T>(Func<Rows, IQueryable<T>> query, string reason)
    {
        await using var db = Fixture.Create();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => query(Rows.Of(db)).ToListAsync(Ct));
        Assert.Contains("could not be translated", error.Message);
        Assert.Contains(reason, error.Message);
    }
}
