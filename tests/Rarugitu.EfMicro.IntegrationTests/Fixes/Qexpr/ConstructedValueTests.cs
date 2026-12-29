namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>Members of values that the query constructs.</summary>
public abstract class ConstructedValueTests(QexprFixture fixture) : CastTestBase(fixture)
{
    private sealed record Positional(string? Note, int Number);

    private record Numbered(int Number);

    private sealed record Inherited(string? Note, int Number) : Numbered(Number);

    private record struct PositionalStruct<T>(T Note, int Number);

    private sealed record Declared(string? Note, int Number)
    {
        public string? Note { get; init; } = Note?.ToUpperInvariant();
    }

    private sealed class Normalized(string? note, int number)
    {
        public string Note { get; } = note?.ToUpperInvariant() ?? "none";

        public int Number { get; } = number;
    }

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
        await SameValuesAsync(q => q.Select(c => new Inherited(c.Note, c.Rank + 1)).Where(p => p.Number > 2 && p.Note != null));
        await SameValuesAsync(q => q.Select(c => new PositionalStruct<string?>(c.Note, c.Rank + 1)).Where(p => p.Number > 2 && p.Note != null));
        await SameValuesAsync(q => q.GroupBy(c => new Positional(null, c.Rank)).Select(g => new { g.Key.Number, Count = g.Count() }).OrderBy(g => g.Number));
    }

    [Fact]
    public async Task Members_that_a_constructor_can_change_are_a_translation_error()
    {
        // The rows' notes are "a", null, "", "d1" and "3": a filter on the arguments finds "a", where the objects have "A".
        await using var db = Db();
        var normalized = db.Casts.Select(c => new Normalized(c.Note, c.Id));
        Func<Task>[] queries =
        [
            () => normalized.Where(n => n.Note == "a").ToListAsync(Ct),
            () => normalized.CountAsync(n => n.Note == "a", Ct),
            () => normalized.OrderBy(n => n.Note).ToListAsync(Ct),
            () => normalized.GroupBy(n => n.Note).Select(g => g.Count()).ToListAsync(Ct),
            () => normalized.Join(db.Casts, n => n.Note, c => c.Note, (n, c) => c.Id).ToListAsync(Ct),
            () => db.Casts.Select(c => new Declared(c.Note, c.Id)).Where(n => n.Note == "a").ToListAsync(Ct),
            () => db.Casts.Where(c => new Normalized(c.Note, c.Id).Note == "a").ExecuteDeleteAsync(Ct),
            () => db.Casts.ExecuteUpdateAsync(s => s.SetProperty(c => c.Note, c => new Normalized(c.Note, c.Id).Note), Ct),
        ];
        foreach (var query in queries)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(query);
            Assert.Contains(".Note' is not known", error.Message);
        }

        // On the client, where the constructor runs, the member has its value.
        Assert.Equal(
            CastSeed.Rows.Select(c => new Normalized(c.Note, c.Id)).Select(n => n.Note),
            await db.Casts.AllowClientEvaluation().OrderBy(c => c.Id).Select(c => new Normalized(c.Note, c.Id)).Select(n => n.Note).ToListAsync(Ct));
    }

    [Fact]
    public async Task An_ordinary_class_is_constructed_from_the_rows()
    {
        await using var db = Db();
        var expected = CastSeed.Rows.Select(c => new Normalized(c.Note, c.Id)).Select(Text).ToList();
        var rows = db.Casts.OrderBy(c => c.Id).Select(c => new Normalized(c.Note, c.Id));

        Assert.Equal(expected, (await rows.ToListAsync(Ct)).Select(Text));
        Assert.Equal(expected[1..3], (await rows.Skip(1).Take(2).ToListAsync(Ct)).Select(Text));
        Assert.Equal(expected, (await rows.Take(10).Distinct().ToListAsync(Ct)).Select(Text).OrderBy(t => t[^1]));
        Assert.Equal(expected, (await rows.Union(rows).ToListAsync(Ct)).Select(Text).OrderBy(t => t[^1]));
        Assert.Equal(
            CastSeed.Rows.Select(c => string.Join(",", CastSeed.Items.Where(i => i.CastId == c.Id).OrderBy(i => i.Id).Select(i => Text(new Normalized(c.Note, i.Id))))),
            (await db.Casts.OrderBy(c => c.Id).Select(c => new { Items = c.Items.OrderBy(i => i.Id).Select(i => new Normalized(c.Note, i.Id)).ToList() }).ToListAsync(Ct))
                .Select(x => string.Join(",", x.Items.Select(Text))));

        static string Text(Normalized n) => n.Note + n.Number;
    }
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class ConstructedValueTests_PostgreSql(QexprPostgreSqlFixture fixture) : ConstructedValueTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class ConstructedValueTests_SqlServer(QexprSqlServerFixture fixture) : ConstructedValueTests(fixture);
