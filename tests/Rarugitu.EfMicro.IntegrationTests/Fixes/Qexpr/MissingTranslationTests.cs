namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>Q-14: members that were not translated, and poor error messages.</summary>
public abstract class MissingTranslationTests(QexprFixture fixture) : QexprTestBase(fixture)
{
    [Fact]
    public async Task String_compare_and_CompareTo()
    {
        await using var db = Db();

        var actual = await db.Nums.OrderBy(n => n.Id)
            .Select(n => new { A = string.Compare(n.Name, "Cy"), B = n.Name.CompareTo("Cy"), C = string.Compare(n.Note, "x"), D = string.Compare("x", n.Note) })
            .ToListAsync(Ct);
        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new { A = Math.Sign(string.Compare(n.Name, "Cy", StringComparison.Ordinal)), B = Math.Sign(string.CompareOrdinal(n.Name, "Cy")), C = Math.Sign(string.CompareOrdinal(n.Note, "x")), D = Math.Sign(string.CompareOrdinal("x", n.Note)) })
            .ToList();

        Assert.Equal(expected, actual);
        Assert.Equal(
            Ids(ExpectedNums.Where(n => string.CompareOrdinal(n.Name, "Cy") > 0)),
            await IdsAsync(db.Nums.Where(n => string.Compare(n.Name, "Cy") > 0)));
    }

    [Fact]
    public async Task Date_functions_on_values_from_outside_the_query()
    {
        await using var db = Db();
        var start = new DateTime(2024, 1, 31, 12, 0, 0, DateTimeKind.Utc);
        var offset = new DateTimeOffset(start);
        var day = new DateOnly(2024, 1, 31);
        var time = new TimeOnly(8, 30);

        var actual = await db.Nums.OrderBy(n => n.Id)
            .Select(n => new { A = start.AddDays(n.I), B = new DateTime(2024, 1, 31, 0, 0, 0, DateTimeKind.Utc).AddMonths(n.I), C = offset.AddMinutes(n.I), D = day.AddDays(n.I), E = time.AddHours(n.I) })
            .ToListAsync(Ct);
        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new { A = start.AddDays(n.I), B = new DateTime(2024, 1, 31, 0, 0, 0, DateTimeKind.Utc).AddMonths(n.I), C = offset.AddMinutes(n.I), D = day.AddDays(n.I), E = time.AddHours(n.I) })
            .ToList();

        Assert.Equal(expected, actual);
        Assert.Equal(expected.Select(e => e.D).Distinct().Order(), (await db.Nums.Select(n => new { D = day.AddDays(n.I) }).Distinct().ToListAsync(Ct)).Select(r => r.D).Order());
    }

    [Fact]
    public async Task Char_overloads_and_the_indexer()
    {
        await using var db = Db();
        var e = 'e';

        var actual = await db.Nums.OrderBy(n => n.Id)
            .Select(n => new
            {
                A = n.Name.Contains('e'),
                B = n.Name.StartsWith('A'),
                C = n.Name.EndsWith(e),
                D = n.Name.IndexOf('e'),
                E = n.Name.Replace('e', 'E'),
                F = n.Name.Trim('A'),
                G = n.Name[0],
                H = n.Name.Contains(n.Grade),
                I = n.Name.ToUpperInvariant(),
                J = n.Name.ToLowerInvariant(),
                K = n.Name.StartsWith(n.Grade),
                L = n.Name.IndexOf(n.Grade),
                M = n.Name.Replace('e', n.Grade),
            })
            .ToListAsync(Ct);

        // Character comparisons follow the column's collation: SQL Server's default one ignores case, so there 'e' is
        // found at the start of "Eve" (the other members give the same results for this data either way).
        var indexOfComparison = Fixture.IsSqlServer ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var expected = ExpectedNums.OrderBy(n => n.Id)
            .Select(n => new
            {
                A = n.Name.Contains('e'),
                B = n.Name.StartsWith('A'),
                C = n.Name.EndsWith(e),
                D = n.Name.IndexOf('e', indexOfComparison),
                E = n.Name.Replace('e', 'E'),
                F = n.Name.Trim('A'),
                G = n.Name[0],
                H = n.Name.Contains(n.Grade),
                I = n.Name.ToUpperInvariant(),
                J = n.Name.ToLowerInvariant(),
                K = n.Name.StartsWith(n.Grade),
                L = n.Name.IndexOf(n.Grade),
                M = n.Name.Replace('e', n.Grade),
            })
            .ToList();

        Assert.Equal(expected, actual);
        Assert.Equal(Ids(ExpectedNums.Where(n => n.Name[1] == 'l' || n.Name[0] == n.Grade)), await IdsAsync(db.Nums.Where(n => n.Name[1] == 'l' || n.Name[0] == n.Grade)));
    }

    [Fact]
    public async Task Trim_with_several_chars()
    {
        await using var db = Db();

        // The filter on T makes the database compute it (a projection alone could run on the client). The quote and the
        // characters special to LIKE are only values.
        var actual = await db.Nums
            .Select(n => new { n.Id, T = n.Name.Trim('e', '\'', 'y', 'A', '%', 'e'), W = n.Name.Trim(new char[] { }) })
            .Where(x => x.T != "#" && x.W != "#")
            .OrderBy(x => x.Id)
            .ToListAsync(Ct);

        // SQL Server's default collation ignores case, so there TRIM also removes the other case of each character.
        char[] chars = Fixture.IsSqlServer ? ['e', 'E', '\'', 'y', 'Y', 'A', 'a', '%'] : ['e', '\'', 'y', 'A', '%'];
        var expected = ExpectedNums.OrderBy(n => n.Id).Select(n => new { n.Id, T = n.Name.Trim(chars), W = n.Name.Trim() }).ToList();
        Assert.Equal(expected, actual);
        Assert.Contains(Fixture.IsSqlServer ? "TRIM(" : "btrim(", db.Nums.Where(n => n.Name.Trim('e', 'y') == "x").ToQueryString());
    }

    [Fact]
    public async Task TrimStart_and_TrimEnd_with_several_chars()
    {
        await using var db = Db();
        var start = db.Nums.Where(n => n.Name.TrimStart('A', 'l', 'B') != n.Name);
        var end = db.Nums.Where(n => n.Name.TrimEnd('e', 'y', 'c') != n.Name);

        if (!Fixture.IsSqlServer)
        {
            Assert.Equal(Ids(ExpectedNums.Where(n => n.Name.TrimStart('A', 'l', 'B') != n.Name)), await IdsAsync(start));
            Assert.Equal(Ids(ExpectedNums.Where(n => n.Name.TrimEnd('e', 'y', 'c') != n.Name)), await IdsAsync(end));
            return;
        }

        // SQL Server 2019 has no LTRIM/RTRIM(x, chars): a translation error, or client evaluation where that is allowed.
        Assert.Contains("could not be translated", (await Assert.ThrowsAsync<InvalidOperationException>(() => start.ToListAsync(Ct))).Message);
        Assert.Contains("could not be translated", (await Assert.ThrowsAsync<InvalidOperationException>(() => end.ToListAsync(Ct))).Message);
        Assert.Equal(
            ExpectedNums.OrderBy(n => n.Id).Select(n => n.Name.TrimEnd('e', 'y', 'c')).ToList(),
            await db.Nums.AllowClientEvaluation().OrderBy(n => n.Id).Select(n => n.Name.TrimEnd('e', 'y', 'c')).ToListAsync(Ct));
    }

    [Fact]
    public async Task StringComparison_overloads_are_clear_translation_errors()
    {
        await using var db = Db();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.Nums.Where(n => n.Name.Equals("alice", StringComparison.OrdinalIgnoreCase)).ToListAsync(Ct));

        Assert.Contains("could not be translated", error.Message);
        Assert.Contains("StringComparison", error.Message);
    }

    [Fact]
    public async Task All_over_the_rows_of_a_group()
    {
        await using var db = Db();

        var actual = await db.Nums.GroupBy(n => n.Active)
            .Select(g => new { g.Key, All = g.All(x => x.I > -6), Some = g.Where(x => x.N != null).All(x => x.N > 0) })
            .OrderBy(g => g.Key)
            .ToListAsync(Ct);
        var expected = ExpectedNums.GroupBy(n => n.Active)
            .Select(g => new { g.Key, All = g.All(x => x.I > -6), Some = g.Where(x => x.N != null).All(x => x.N > 0) })
            .OrderBy(g => g.Key)
            .ToList();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task A_single_result_subquery_over_another_set_is_joined()
    {
        await using var db = Db();

        var actual = await db.DocRefs.IgnoreQueryFilters().OrderBy(r => r.Id)
            .Select(r => new { r.Id, Title = db.Docs.IgnoreQueryFilters().First(d => d.Id == r.DocId).Title })
            .ToListAsync(Ct);

        Assert.Equal(QexprSeed.DocRefs.Select(r => new { r.Id, QexprSeed.Docs.First(d => d.Id == r.DocId).Title }).ToList(), actual);
    }

    [Fact]
    public async Task FindAsync_with_null_keys_throws_argument_exceptions()
    {
        await using var db = Db();

        await Assert.ThrowsAsync<ArgumentNullException>(async () => await db.Nums.FindAsync(null, Ct));
        var element = await Assert.ThrowsAsync<ArgumentException>(async () => await db.Nums.FindAsync(new object?[] { null }, Ct));

        Assert.Contains("null", element.Message);
        Assert.Equal(1, (await db.Nums.FindAsync([1], Ct))!.Id);
    }

    [Fact]
    public async Task IgnoreQueryFilters_with_an_unknown_name_throws()
    {
        await using var db = Db();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Docs.IgnoreQueryFilters(["Nope"]).ToListAsync(Ct));
        var known = await db.Docs.IgnoreQueryFilters(["SoftDelete"]).CountAsync(Ct);

        Assert.Contains("'Nope'", error.Message);
        Assert.Contains("'SoftDelete'", error.Message);
        Assert.Equal(QexprSeed.Docs.Length, known);
    }

    [Fact]
    public async Task ToArray_in_a_collection_projection()
    {
        await using var db = Db();

        var actual = await db.Docs.OrderBy(d => d.Id)
            .Select(d => new { d.Id, Refs = db.DocRefs.Where(r => r.DocId == d.Id).OrderBy(r => r.Id).Select(r => r.Id).ToArray() })
            .ToListAsync(Ct);

        var expected = QexprSeed.Docs.Where(d => !d.IsDeleted).OrderBy(d => d.Id)
            .Select(d => d.Id + ":" + string.Join(",", QexprSeed.DocRefs.Where(r => r.DocId == d.Id).OrderBy(r => r.Id).Select(r => r.Id)));
        Assert.Equal(expected, actual.Select(a => a.Id + ":" + string.Join(",", a.Refs)));
    }

    private static List<int> Ids(IQueryable<QxNum> query) => query.Select(n => n.Id).OrderBy(i => i).ToList();

    private static Task<List<int>> IdsAsync(IQueryable<QxNum> query) => query.Select(n => n.Id).OrderBy(i => i).ToListAsync(Ct);
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class MissingTranslationTests_PostgreSql(QexprPostgreSqlFixture fixture) : MissingTranslationTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class MissingTranslationTests_SqlServer(QexprSqlServerFixture fixture) : MissingTranslationTests(fixture);
