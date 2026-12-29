using System.Linq.Expressions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>
/// Casts between enums and numbers keep C#'s meaning: every query returns what LINQ to Objects returns over the same rows.
/// </summary>
public abstract class EnumCastTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    [Fact]
    public async Task An_enum_cast_to_a_number_compares_as_that_number()
    {
        var (small, large, huge, fraction, exact) = (2, 257, 4294967297L, 0.5, 1m);
        await SameRowsAsync(
            c => (int)c.Level == 257,
            c => (int)c.Level != 257,
            c => (int)c.Level == 2,
            c => (int)c.Level < 300,
            c => (int)c.Level > -1,
            c => 300 > (int)c.Level,
            c => (int)c.Level == small,
            c => (int)c.Level == large,
            c => (int)c.Level < large,
            c => large > (int)c.Level,
            c => (int?)c.OptLevel == 256,
            c => (int?)c.OptLevel != 257,
            c => (int?)c.OptLevel == large,
            c => (int?)c.OptLevel == null,
            c => (byte)c.Level == 200,
            c => (byte)(int)c.Level == 200,
            c => (int)c.State == 1,
            c => (int)c.State >= small,
            c => (long)c.State == 4294967297L,
            c => (long)c.State != huge,
            c => (long)c.State < huge,
            c => (double)c.State > 0.5,
            c => (double)c.State > fraction,
            c => (double)c.State == 1.0,
            c => (decimal)c.State == exact,
            c => (int)c.Shift == -5,
            c => (int)c.Shift < 70000,
            c => (long)c.Big == 1L,
            c => (long)c.Big == huge,
            c => (int)c.LongState == 5,
            c => (int)c.LongState == small,
            c => (int)c.CastState >= 1,
            c => (int)c.State == c.Rank,
            c => (int)c.Level == c.SmallRank,
            c => (int)c.Level > c.Rank,
            c => (int)c.State == (int)c.Level,
            c => (int)c.State < (int)c.Shift,
            c => (int?)c.OptState == c.OptRank,
            c => (int?)c.OptState != c.OptRank,
            c => ((int)c.State).Equals(5),
            c => new[] { 1, 257 }.Contains((int)c.Level),
            c => (int)c.TextState == 1,
            c => (int)c.TextState != 5,
            c => (int?)c.OptTextState == null);
    }

    [Fact]
    public async Task An_enum_cast_to_a_number_computes_as_that_number()
    {
        var (two, half, huge) = (2.0, 0.5m, 4294967297L);
        await SameValuesAsync(q => q.Select(c => new
        {
            A = (int)c.Level + 300,
            B = (int)c.State - 1,
            C = (double)c.State / 2.0,
            D = (double)c.State / two,
            E = (double)c.State / (double)(c.State + 1),
            F = (decimal)c.State * half,
            G = (long)c.State + huge,
            H = (int)c.Shift * 1000,
            I = (int)c.LongState % 2,
            J = (int)c.CastState + 1,
        }));
        await SameValuesAsync(q => q.Select(c => new
        {
            K = (int?)c.OptLevel + 300,
            L = -(int)c.State,
            M = (int)c.Marks & 3,
            N = ~(int)c.State,
            O = (int?)c.OptState ?? -1,
            P = Math.Max((int)c.State, 2),
            Q = (long)c.Big + 1,
            R = (int)c.TextState, // read as the enum, cast on the client
            S = (int)c.State == 1 ? 10 : (int)c.Level,
            T = (short)c.State,
        }));
        await SameValuesAsync(q => q.OrderBy(c => (int)c.Shift + (int)c.State).ThenBy(c => c.Id).Select(c => c.Id));
        await SameValuesAsync(q => q.GroupBy(c => (int)c.State).OrderBy(g => g.Key).Select(g => new { g.Key, N = g.Count() }));
    }

    [Fact]
    public async Task A_number_cast_to_an_enum_compares_and_reads_as_that_enum()
    {
        var paid = QxState.Paid;
        QxState? noState = null;
        var states = new List<QxState> { QxState.Paid, QxState.Shipped };
        await SameRowsAsync(
            c => (QxState)c.Rank == QxState.Paid,
            c => (QxState)c.Rank != QxState.Paid,
            c => (QxState)c.Rank == paid,
            c => (QxState?)c.OptRank == QxState.Paid,
            c => (QxState?)c.OptRank == noState,
            c => ((QxState)c.Rank).Equals(QxState.Paid),
            c => (QxState)c.Rank > QxState.New,
            c => (QxState)c.Rank == c.State,
            c => c.State == (QxState)c.Rank,
            c => (QxState)c.Rank == (QxState)77,
            c => (QxLevel)c.SmallRank == QxLevel.High,
            c => (QxLevel)c.SmallRank == c.Level,
            c => (QxState)(c.Rank + 1) == QxState.Paid,
            c => (QxState)(int)c.Level == QxState.Paid,
            c => (QxMarks)c.SmallRank == (QxMarks.A | QxMarks.B),
            c => ((QxMarks)c.SmallRank & QxMarks.A) != 0,
            c => ((QxMarks)c.SmallRank).HasFlag(QxMarks.B),
            c => states.Contains((QxState)c.Rank),
            c => new[] { QxState.Paid, QxState.New }.Contains((QxState)c.Rank),
            c => ((QxState)c.Rank).ToString() == "Shipped");
        await SameValuesAsync(q => q.Select(c => new
        {
            A = (QxState)c.Rank,
            B = (QxState?)c.OptRank,
            C = ((QxState)c.Rank).ToString(),
            D = "s:" + (QxState)c.Rank,
            E = (QxLevel)c.SmallRank,
            F = (QxShift)(short)c.Rank,
            G = (QxState)c.LongState,
            H = (QxState)(c.Rank + 1),
        }));
    }

    [Fact]
    public async Task Enum_operators_and_comparisons_of_enums_are_unchanged()
    {
        var (level, marks, state) = (QxLevel.Mid, QxMarks.A, QxState.Paid);
        await SameRowsAsync(
            c => c.State == QxState.Paid,
            c => c.State == state,
            c => c.State != c.OptState,
            c => c.Level > QxLevel.Low,
            c => c.Level == level,
            c => c.OptLevel == level,
            c => c.LongState == QxState.Paid,
            c => c.LongState == c.State,
            c => c.TextState == QxState.Paid,
            c => c.TextState == state,
            c => c.OptTextState == state,
            c => c.TextState == c.OptTextState,
            c => c.CastState == state,
            c => (c.Marks & QxMarks.A) != 0,
            c => (c.Marks & QxMarks.C) == QxMarks.C,
            c => (c.Marks & marks) == marks,
            c => (c.Marks & ~QxMarks.A) != 0,
            c => (c.Marks | QxMarks.A) == QxMarks.A,
            c => (c.Marks ^ QxMarks.B) == QxMarks.None,
            c => c.Marks.HasFlag(marks));
        await SameValuesAsync(q => q.Select(c => new { A = c.Marks & (QxMarks.A | QxMarks.B), B = c.Marks | QxMarks.C, C = c.State + 1, D = c.Marks ^ marks }));
    }

    [Fact]
    public async Task Text_joined_with_an_enum_has_its_name_and_with_its_number_the_number()
    {
        var prefix = "k";
        var state = QxState.Paid;
        await SameValuesAsync(q => q.Select(c => new
        {
            A = prefix + (int)c.State,
            B = "s: " + c.State,
            C = c.State + "!",
            D = "s: " + c.TextState,
            E = c.TextState + "!",
            F = c.Note + (int)c.Level,
            G = "l: " + c.Level,
            H = "n: " + (int?)c.OptState,
            I = "o: " + c.OptState,
            J = "p: " + c.LongState,
        }));
        await SameValuesAsync(q => q.Select(c => new
        {
            A = ((int)c.State).ToString(),
            B = c.Level.ToString(),
            C = (c.Id > 2 ? QxState.New : QxState.Paid).ToString(),
            D = "c: " + (c.Id > 2 ? QxState.New : QxState.Paid),
            E = c.Note + state,
            F = c.CastState.ToString(),
        }));
        await SameRowsAsync(
            c => c.Note + (int)c.State == "a0",
            c => "s: " + c.State == "s: Paid",
            c => ((int)c.State).ToString() == "5",
            c => c.Note + (int)c.State == "33");
    }

    [Fact]
    public async Task The_number_of_an_enum_is_aggregated()
    {
        await SameValuesAsync(q => q.GroupBy(c => c.State).OrderBy(g => g.Key).Select(g => new
        {
            g.Key,
            Sum = g.Sum(c => (int)c.Level),
            Average = g.Average(c => (int)c.State),
            Max = g.Max(c => (int)c.Shift),
            Longs = g.Sum(c => (long)c.State),
        }));
        await using var db = Db();
        Assert.Equal(CastSeed.Rows.Sum(c => (int)c.State), await db.Casts.SumAsync(c => (int)c.State, Ct));
        Assert.Equal(CastSeed.Rows.Average(c => (int)c.Level), await db.Casts.AverageAsync(c => (int)c.Level, Ct));
    }

    [Fact]
    public async Task A_delete_with_a_number_outside_the_enum_deletes_nothing()
    {
        await using var db = Db();
        await using var transaction = await db.BeginTransactionAsync(Ct);
        var outside = 257;

        Assert.Equal(0, await db.Casts.Where(c => (int)c.Level == 257).ExecuteDeleteAsync(Ct));
        Assert.Equal(0, await db.Casts.Where(c => (int)c.Level == outside).ExecuteDeleteAsync(Ct));
        // On SQL Server the member name Paid would have been read as the column [Paid].
        Assert.Equal(2, await db.Casts.Where(c => (QxState)c.Rank == QxState.Paid).ExecuteDeleteAsync(Ct));
        Assert.Equal([2, 3, 4], await db.Casts.OrderBy(c => c.Id).Select(c => c.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Casts_are_stored_as_the_value_they_give()
    {
        await using var db = Db();
        await using var transaction = await db.BeginTransactionAsync(Ct);
        var prefix = "k";

        await db.Casts.ExecuteUpdateAsync(
            s => s.SetProperty(c => c.Note, c => prefix + (int)c.State).SetProperty(c => c.Paid, c => (int)c.Level + 300)
                .SetProperty(c => c.OptState, c => (QxState)c.Rank).SetProperty(c => c.LongState, c => c.State),
            Ct);

        Assert.Equal(
            CastSeed.Rows.Select(c => new { Note = (string?)(prefix + (int)c.State), Paid = (int)c.Level + 300, OptState = (QxState?)c.Rank, LongState = c.State }).ToList(),
            await db.Casts.OrderBy(c => c.Id).Select(c => new { c.Note, c.Paid, c.OptState, c.LongState }).ToListAsync(Ct));
    }

    [Fact]
    public async Task The_number_of_an_enum_stored_as_text_is_a_translation_error()
    {
        await using var db = Db();
        var (prefix, number, outside) = ("k", 1, 257);
        await SameRowsAsync(c => (int)c.TextState == number, c => (int?)c.OptTextState != number);
        IQueryable<int>[] queries =
        [
            db.Casts.Where(c => prefix + (int)c.TextState == "k1").Select(c => c.Id),
            db.Casts.Where(c => (int)c.TextState + 1 == 2).Select(c => c.Id),
            db.Casts.Where(c => (int)c.TextState == c.Rank).Select(c => c.Id),
            db.Casts.Where(c => (double)c.TextState == 0.5).Select(c => c.Id),
            db.Casts.OrderBy(c => (int)c.TextState).Select(c => c.Id),
            db.Casts.Where(c => c.TextState == c.State).Select(c => c.Id),
        ];
        foreach (var query in queries)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => query.ToListAsync(Ct));
            Assert.Contains("could not be translated", error.Message);
            Assert.Contains("the enum ", error.Message);
        }

        // The value of a captured number is only known when the query runs.
        Assert.Equal(CastSeed.Rows.Length, await db.Casts.CountAsync(c => (int)c.TextState != outside, Ct));
        Assert.Equal(0, await db.Casts.CountAsync(c => (int)c.TextState == outside, Ct));
    }

    [Fact]
    public async Task SetProperty_does_not_mix_enums_that_are_stored_differently()
    {
        await using var db = Db();
        await using var transaction = await db.BeginTransactionAsync(Ct);

        foreach (var update in new Func<Task<int>>[]
                 {
                     () => db.Casts.ExecuteUpdateAsync(s => s.SetProperty(c => c.TextState, c => c.State), Ct),
                     () => db.Casts.ExecuteUpdateAsync(s => s.SetProperty(c => c.State, c => c.TextState), Ct),
                     () => db.Casts.ExecuteUpdateAsync(s => s.SetProperty(c => c.TextState, c => (QxState)c.Rank), Ct),
                 })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(update);
            Assert.Contains("the value has a different value conversion than the property", error.Message);
        }

        await db.Casts.ExecuteUpdateAsync(s => s.SetProperty(c => c.OptTextState, c => c.TextState), Ct);
        Assert.Equal(
            CastSeed.Rows.Select(c => new { c.State, c.TextState, OptTextState = (QxState?)c.TextState }).ToList(),
            await db.Casts.OrderBy(c => c.Id).Select(c => new { c.State, c.TextState, c.OptTextState }).ToListAsync(Ct));
    }

    private async Task SameRowsAsync(params Expression<Func<QxCast, bool>>[] predicates)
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

    private async Task SameValuesAsync<T>(Func<IQueryable<QxCast>, IQueryable<T>> query)
    {
        await using var db = Db();
        Assert.Equal(query(CastSeed.Rows.AsQueryable()).ToList(), await query(db.Casts.OrderBy(c => c.Id)).ToListAsync(Ct));
    }
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class EnumCastTests_PostgreSql(QexprPostgreSqlFixture fixture) : EnumCastTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class EnumCastTests_SqlServer(QexprSqlServerFixture fixture) : EnumCastTests(fixture);
