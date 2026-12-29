using System.Linq.Expressions;
using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>
/// String methods on <c>char(n)</c>/<c>nchar(n)</c> columns: a pattern or argument of the column's type is padded with
/// blanks, which count in <c>LIKE</c>, <c>CHARINDEX</c>, <c>REPLACE</c> and <c>+</c>.
/// </summary>
[Collection(TypesSqlServerCollection.Name)]
public sealed class FixedLengthTextTests(TypesSqlServerFixture fixture) : ProviderTestBase(fixture)
{
    private async Task MatchesAsync(int[] ids, Expression<Func<PvSqlRow, bool>> predicate)
    {
        await using var db = new PvSqlDb(Fixture.Options<PvSqlDb>());
        Assert.Equal(ids, await db.PvSqlRows.Where(predicate).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Patterns_are_not_padded()
    {
        var (start, middle, end, pattern) = ("ab", "bc", "ef", "ab%");

        await MatchesAsync([1, 2], r => r.Ch.StartsWith("ab") && r.NCh.StartsWith("ab"));
        await MatchesAsync([1, 2], r => r.Ch.StartsWith(start) && r.NCh.StartsWith(start));
        await MatchesAsync([1, 2], r => r.Ch.Contains("bc") && r.NCh.Contains("bc"));
        await MatchesAsync([1, 2], r => r.Ch.Contains(middle) && r.NCh.Contains(middle));
        await MatchesAsync([2], r => r.Ch.EndsWith("ef") && r.NCh.EndsWith("ef"));
        await MatchesAsync([2], r => r.Ch.EndsWith(end) && r.NCh.EndsWith(end));
        await MatchesAsync([1, 2], r => MicroFunctions.Like(r.Ch, "ab%") && MicroFunctions.Like(r.NCh, "ab%"));
        await MatchesAsync([1, 2], r => MicroFunctions.Like(r.Ch, pattern) && MicroFunctions.Like(r.NCh, pattern, "\\"));
    }

    [Fact]
    public async Task Arguments_are_not_padded()
    {
        var (old, @new, longer) = ("b", "X", "-longer-suffix");

        await SameSqlRowAsync(r => new { A = r.Ch.Replace("b", "X"), B = r.NCh.Replace(old, @new), C = r.Ch.Replace("bc", "") });
        await SameSqlRowAsync(r => new { A = r.Ch.IndexOf("b"), B = r.NCh.IndexOf(old), C = r.Ch.IndexOf('c') });
        await SameSqlRowAsync(r => new { A = "!" + r.Ch, B = r.NCh + "!", C = r.Ch + longer, D = longer + r.NCh, E = r.Ch + "/" + r.NCh });
        await SameSqlRowAsync(r => new { A = r.Ch.Trim('a'), B = (r.Ch + "-longer-suffix").Length, C = r.Ch.Trim() + "." });
    }

    [Fact]
    public async Task Comparisons_still_ignore_trailing_blanks()
    {
        var value = "abc";

        await MatchesAsync([1], r => r.Ch == "abc" && r.NCh == value);
        await MatchesAsync([1], r => new[] { "abc", "zz" }.Contains(r.Ch));
        await MatchesAsync([1], r => r.Ch.Replace("b", "X") == "aXc");
    }
}
