using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

// QRY-7 null semantics and QRY-4 member/method translation.
// NullPairs: 1 (A=1,B=1,S=x,T=x,F=true) 2 (1,2,x,y,false) 3 (1,null,x,null,null) 4 (null,1,null,x,true) 5 (null,null,null,null,null)
// TextRows: 1 abc, 2 ABC, 3 a%c, 4 a_c, 5 a[c], 6 O'Brien, 7 zażółć gęślą jaźń, 8 '', 9 NULL, 10 '  padded  ', 11 abcabc, 12 日本語, 13 '   '
public abstract partial class QrySpecTests
{
    private async Task<int[]> NullPairIds(Func<IQueryable<NullPair>, IQueryable<NullPair>> query)
    {
        await using var db = Fixture.Shop();
        return Sorted((await query(db.NullPairs).ToListAsync(Ct)).Select(r => r.Id));
    }

    private async Task<int[]> TextIds(Func<IQueryable<TextRow>, IQueryable<TextRow>> query)
    {
        await using var db = Fixture.Shop();
        return Sorted((await query(db.TextRows).ToListAsync(Ct)).Select(r => r.Id));
    }

    // ------------------------------------------------------------------ QRY-7: C# null semantics

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public async Task Equality_between_two_nullable_columns_treats_null_equal_to_null()
    {
        AssertSeq([1, 5], await NullPairIds(q => q.Where(r => r.A == r.B)));
        AssertSeq([2, 3, 4], await NullPairIds(q => q.Where(r => r.A != r.B)));
        AssertSeq([1, 5], await NullPairIds(q => q.Where(r => r.S == r.T)));
        AssertSeq([2, 3, 4], await NullPairIds(q => q.Where(r => r.S != r.T)));
    }

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public async Task Negated_comparisons_are_the_exact_complement()
    {
        AssertSeq([2, 3, 4], await NullPairIds(q => q.Where(r => !(r.A == r.B))));
        AssertSeq([1, 5], await NullPairIds(q => q.Where(r => !(r.A != r.B))));

        // C#: (int?)null > x is false, so its negation is true. SQL's NOT (NULL > x) would be unknown.
        AssertSeq([2], await NullPairIds(q => q.Where(r => r.B > r.A)));
        AssertSeq([1, 3, 4, 5], await NullPairIds(q => q.Where(r => !(r.B > r.A))));
        AssertSeq([1, 2, 3, 4, 5], await NullPairIds(q => q.Where(r => !(r.A > 5))));
    }

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public async Task Comparison_with_null_constant_and_with_values()
    {
        AssertSeq([4, 5], await NullPairIds(q => q.Where(r => r.A == null)));
        AssertSeq([1, 2, 3], await NullPairIds(q => q.Where(r => r.A != null)));
        AssertSeq([1, 2, 3], await NullPairIds(q => q.Where(r => r.A == 1)));

        // C#: null != 1 is true, so rows with A = NULL are included.
        AssertSeq([4, 5], await NullPairIds(q => q.Where(r => r.A != 1)));
        AssertSeq([2, 3, 5], await NullPairIds(q => q.Where(r => r.B != 1)));
        AssertSeq([2, 3, 5], await NullPairIds(q => q.Where(r => r.T != "x")));
    }

    [Fact]
    [Trait("Requirement", "QRY-7")]
    [Trait("Requirement", "QRY-9")]
    public async Task Comparison_with_parameters_that_may_be_null()
    {
        int? nothing = null;
        int? one = 1;
        string? noText = null;

        AssertSeq([4, 5], await NullPairIds(q => q.Where(r => r.A == nothing)));
        AssertSeq([1, 2, 3], await NullPairIds(q => q.Where(r => r.A != nothing)));
        AssertSeq([1, 2, 3], await NullPairIds(q => q.Where(r => r.A == one)));
        AssertSeq([4, 5], await NullPairIds(q => q.Where(r => r.A != one)));
        AssertSeq([3, 5], await NullPairIds(q => q.Where(r => r.T == noText)));
        AssertSeq([1, 2, 4], await NullPairIds(q => q.Where(r => r.T != noText)));
    }

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public async Task Nullable_bool_comparisons()
    {
        AssertSeq([1, 4], await NullPairIds(q => q.Where(r => r.F == true)));
        AssertSeq([2], await NullPairIds(q => q.Where(r => r.F == false)));
        AssertSeq([2, 3, 5], await NullPairIds(q => q.Where(r => r.F != true)));
        AssertSeq([2, 3, 5], await NullPairIds(q => q.Where(r => !(r.F == true))));
        AssertSeq([3, 5], await NullPairIds(q => q.Where(r => r.F == null)));
        AssertSeq([1, 4], await NullPairIds(q => q.Where(r => r.F ?? false)));
    }

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public async Task Contains_on_a_list_holding_null_matches_null_rows()
    {
        List<int?> twoOrNull = [2, null];
        List<int?> oneOrNull = [1, null];
        List<int?> onlyOne = [1];

        AssertSeq([4, 5], await NullPairIds(q => q.Where(r => twoOrNull.Contains(r.A))));
        AssertSeq([1, 2, 3, 4, 5], await NullPairIds(q => q.Where(r => oneOrNull.Contains(r.A))));
        Assert.Empty(await NullPairIds(q => q.Where(r => !oneOrNull.Contains(r.A))));

        // C#: a null A is not in [1], so !Contains is true. SQL's A NOT IN (1) would be unknown for NULL.
        AssertSeq([4, 5], await NullPairIds(q => q.Where(r => !onlyOne.Contains(r.A))));
    }

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public async Task Projected_comparisons_and_coalesce_follow_csharp()
    {
        await using var db = Fixture.Shop();

        var rows = await db.NullPairs.OrderBy(r => r.Id)
            .Select(r => new { r.Id, Same = r.A == r.B, Different = r.S != r.T, A = r.A ?? -1 })
            .ToListAsync(Ct);

        AssertSeq([true, false, false, false, true], rows.Select(r => r.Same));
        AssertSeq([false, true, true, true, false], rows.Select(r => r.Different));
        AssertSeq([1, 1, 1, -1, -1], rows.Select(r => r.A));
        AssertSeq([4, 5], await NullPairIds(q => q.Where(r => (r.A ?? 0) == 0)));
    }

    // ------------------------------------------------------------------ QRY-4: strings

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task Contains_StartsWith_EndsWith_with_literals()
    {
        AssertSeq([1, 11], await TextIds(q => q.Where(t => t.Value!.Contains("b"))));
        AssertSeq([1, 3, 4, 5, 11], await TextIds(q => q.Where(t => t.Value!.StartsWith("a"))));
        AssertSeq([1, 3, 4, 11], await TextIds(q => q.Where(t => t.Value!.EndsWith("c"))));
    }

    [Theory]
    [Trait("Requirement", "QRY-4")]
    [Trait("Requirement", "QRY-9")]
    [InlineData("%", new[] { 3 })]
    [InlineData("_", new[] { 4 })]
    [InlineData("[", new[] { 5 })]
    [InlineData("]", new[] { 5 })]
    [InlineData("'", new[] { 6 })]
    [InlineData("[c]", new[] { 5 })]
    [InlineData("本", new[] { 12 })]
    [InlineData("gęślą", new[] { 7 })]
    public async Task Contains_parameter_matches_wildcard_characters_literally(string needle, int[] expected)
        => Assert.Equal(expected, await TextIds(q => q.Where(t => t.Value!.Contains(needle))));

    [Theory]
    [Trait("Requirement", "QRY-4")]
    [Trait("Requirement", "QRY-9")]
    [InlineData("a%", new[] { 3 })]
    [InlineData("a_", new[] { 4 })]
    [InlineData("a[", new[] { 5 })]
    [InlineData("ab", new[] { 1, 11 })]
    [InlineData("O'", new[] { 6 })]
    [InlineData("zażółć", new[] { 7 })]
    [InlineData("  ", new[] { 10, 13 })]
    public async Task StartsWith_parameter_matches_wildcard_characters_literally(string prefix, int[] expected)
        => Assert.Equal(expected, await TextIds(q => q.Where(t => t.Value!.StartsWith(prefix))));

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task StartsWith_and_EndsWith_with_wildcard_literals_and_empty_strings()
    {
        var empty = "";
        var bracket = "]";

        AssertSeq([3], await TextIds(q => q.Where(t => t.Value!.StartsWith("a%"))));
        AssertSeq([4], await TextIds(q => q.Where(t => t.Value!.StartsWith("a_"))));
        AssertSeq([5], await TextIds(q => q.Where(t => t.Value!.EndsWith(bracket))));

        // Every non-null string starts with "" (C#); NULL rows don't match.
        AssertSeq([1, 2, 3, 4, 5, 6, 7, 8, 10, 11, 12, 13], await TextIds(q => q.Where(t => t.Value!.StartsWith(empty))));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task Equality_with_quotes_unicode_empty_and_null()
    {
        var obrien = "O'Brien";

        AssertSeq([6], await TextIds(q => q.Where(t => t.Value == "O'Brien")));
        AssertSeq([6], await TextIds(q => q.Where(t => t.Value == obrien)));
        AssertSeq([12], await TextIds(q => q.Where(t => t.Value == "日本語")));
        AssertSeq([7], await TextIds(q => q.Where(t => t.Value == "zażółć gęślą jaźń")));
        AssertSeq([9], await TextIds(q => q.Where(t => t.Value == null)));

        var empty = await TextIds(q => q.Where(t => t.Value == ""));
        Assert.Contains(8, empty);
        Assert.DoesNotContain(9, empty);
        Assert.DoesNotContain(1, empty);
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task IsNullOrEmpty_and_IsNullOrWhiteSpace()
    {
        AssertSeq([8, 9], await TextIds(q => q.Where(t => t.Id != 13 && string.IsNullOrEmpty(t.Value))));
        AssertSeq([8, 9, 13], await TextIds(q => q.Where(t => string.IsNullOrWhiteSpace(t.Value))));
        AssertSeq([1, 2, 3, 4, 5, 6, 7, 10, 11, 12], await TextIds(q => q.Where(t => t.Id != 13 && !string.IsNullOrEmpty(t.Value))));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task Case_trim_length_substring_indexof_replace()
    {
        AssertSeq([1, 2], await TextIds(q => q.Where(t => t.Value!.ToUpper() == "ABC")));
        AssertSeq([1, 2], await TextIds(q => q.Where(t => t.Value!.ToLower() == "abc")));
        AssertSeq([10], await TextIds(q => q.Where(t => t.Value!.Trim() == "padded")));
        AssertSeq([1, 2, 3, 4, 12], await TextIds(q => q.Where(t => t.Id <= 12 && t.Id != 10 && t.Value!.Length == 3)));
        AssertSeq([1, 11], await TextIds(q => q.Where(t => t.Value!.Substring(1, 2) == "bc")));
        AssertSeq([1, 3, 4, 5, 11], await TextIds(q => q.Where(t => t.Value!.IndexOf("c") == 2)));
        AssertSeq([1], await TextIds(q => q.Where(t => t.Value!.Replace("a", "x") == "xbc")));
        AssertSeq([1], await TextIds(q => q.Where(t => t.Value + "!" == "abc!")));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task String_functions_in_projections()
    {
        await using var db = Fixture.Shop();

        var row = await db.TextRows.Where(t => t.Id == 7)
            .Select(t => new { Upper = t.Value!.ToUpper(), Length = t.Value!.Length, Sub = t.Value!.Substring(0, 6), Index = t.Value!.IndexOf("gęślą") })
            .SingleAsync(Ct);

        Assert.Equal(("ZAŻÓŁĆ GĘŚLĄ JAŹŃ", 17, "zażółć", 7), (row.Upper, row.Length, row.Sub, row.Index));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task MicroFunctions_Like_with_patterns_and_an_escape_character()
    {
        AssertSeq([1, 3, 4, 5, 11], await TextIds(q => q.Where(t => MicroFunctions.Like(t.Value, "a%"))));
        AssertSeq([1, 3, 4], await TextIds(q => q.Where(t => MicroFunctions.Like(t.Value, "a_c"))));
        AssertSeq([3], await TextIds(q => q.Where(t => MicroFunctions.Like(t.Value, "a!%%", "!"))));
        AssertSeq([4], await TextIds(q => q.Where(t => MicroFunctions.Like(t.Value, "a!_c", "!"))));
    }

    // ------------------------------------------------------------------ QRY-4: math, dates, enums

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task Math_functions()
    {
        await using var db = Fixture.Shop();

        // Prices: 1.50, 4.00, 35.00, 7.25, 120.00
        AssertSeq([1], Sorted((await db.Products.Where(p => Math.Ceiling(p.Price) == 2m).ToListAsync(Ct)).Select(p => p.Id)));
        AssertSeq([4], Sorted((await db.Products.Where(p => Math.Floor(p.Price) == 7m).ToListAsync(Ct)).Select(p => p.Id)));
        AssertSeq([1], Sorted((await db.Products.Where(p => Math.Round(p.Price) == 2m).ToListAsync(Ct)).Select(p => p.Id)));
        AssertSeq([5], Sorted((await db.Orders.Where(o => Math.Abs(o.Total - 100m) < 1m).ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([1, 2, 4], Sorted((await db.Products.Where(p => Math.Max(p.Price, 10m) == 10m).ToListAsync(Ct)).Select(p => p.Id)));
        AssertSeq([3, 5], Sorted((await db.Products.Where(p => Math.Min(p.Price, 10m) == 10m).ToListAsync(Ct)).Select(p => p.Id)));
        Assert.Equal(7.3m, await db.Products.Where(p => p.Id == 4).Select(p => Math.Round(p.Price + 0.05m, 1)).SingleAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    [Trait("Requirement", "MAP-9")]
    public async Task DateOnly_members_and_AddDays()
    {
        await using var db = Fixture.Shop();
        var march = new DateOnly(2026, 3, 1);

        AssertSeq([3, 4, 5, 6, 7], Sorted((await db.Orders.Where(o => o.PlacedOn >= march).ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([3, 4], Sorted((await db.Orders.Where(o => o.PlacedOn.Month == 3).ToListAsync(Ct)).Select(o => o.Id)));
        Assert.Equal(7, await db.Orders.CountAsync(o => o.PlacedOn.Year == 2026, Ct));
        AssertSeq([5], Sorted((await db.Orders.Where(o => o.PlacedOn.Day == 1).ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([7], Sorted((await db.Orders.Where(o => o.PlacedOn.AddDays(10) > new DateOnly(2026, 6, 25)).ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([1, 2], Sorted((await db.Orders.Where(o => o.PlacedOn.AddMonths(1) < march.AddDays(15)).ToListAsync(Ct)).Select(o => o.Id)));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    [Trait("Requirement", "MAP-9")]
    public async Task DateTimeOffset_comparisons_use_the_instant()
    {
        await using var db = Fixture.Shop();
        var utcCutoff = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        // 08:00+01:00 is Carol's exact sign-up instant (07:00 UTC).
        var localCutoff = new DateTimeOffset(2026, 2, 1, 8, 0, 0, TimeSpan.FromHours(1));

        AssertSeq([1, 2], Sorted((await db.Customers.Where(c => c.SignedUpAt < utcCutoff).ToListAsync(Ct)).Select(c => c.Id)));
        AssertSeq([3, 4, 5], Sorted((await db.Customers.Where(c => c.SignedUpAt >= localCutoff).ToListAsync(Ct)).Select(c => c.Id)));
        AssertSeq([3], Sorted((await db.Customers.Where(c => c.SignedUpAt == localCutoff).ToListAsync(Ct)).Select(c => c.Id)));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    [Trait("Requirement", "MAP-9")]
    public async Task DateTime_TimeOnly_and_TimeSpan_members()
    {
        await using var db = Fixture.Shop();
        var newYear = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var seeded = db.TypeRows.Where(t => t.Id <= 3);

        AssertSeq([1, 3], Sorted((await seeded.Where(t => t.DateTime > newYear).ToListAsync(Ct)).Select(t => t.Id)));
        AssertSeq([1, 3], Sorted((await seeded.Where(t => t.DateTime.Year == 2026).ToListAsync(Ct)).Select(t => t.Id)));
        AssertSeq([2], Sorted((await seeded.Where(t => t.DateTime.AddSeconds(1) >= newYear && t.DateTime < newYear).ToListAsync(Ct)).Select(t => t.Id)));
        AssertSeq([3], Sorted((await seeded.Where(t => t.DateTime.AddHours(-12).Day == 30 && t.DateTime.Month == 6).ToListAsync(Ct)).Select(t => t.Id)));
        AssertSeq([1], Sorted((await seeded.Where(t => t.Time < new TimeOnly(12, 0)).ToListAsync(Ct)).Select(t => t.Id)));
        AssertSeq([2], Sorted((await seeded.Where(t => t.Time.Hour == 23).ToListAsync(Ct)).Select(t => t.Id)));
        AssertSeq([1, 3], Sorted((await seeded.Where(t => t.Span > TimeSpan.FromHours(1)).ToListAsync(Ct)).Select(t => t.Id)));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    [Trait("Requirement", "MAP-9")]
    public async Task Enums_stored_as_numbers_and_HasFlag()
    {
        await using var db = Fixture.Shop();
        var priority = Perks.Priority;

        AssertSeq([1, 3], Sorted((await db.Customers.Where(c => c.Tier == CustomerTier.Gold).ToListAsync(Ct)).Select(c => c.Id)));
        AssertSeq([1, 2, 3], Sorted((await db.Customers.Where(c => c.Tier > CustomerTier.Bronze).ToListAsync(Ct)).Select(c => c.Id)));
        AssertSeq([1, 3], Sorted((await db.Customers.Where(c => c.Perks.HasFlag(Perks.FreeShipping)).ToListAsync(Ct)).Select(c => c.Id)));
        AssertSeq([3], Sorted((await db.Customers.Where(c => c.Perks.HasFlag(priority)).ToListAsync(Ct)).Select(c => c.Id)));
        AssertSeq([1, 4], Sorted((await db.Customers.Where(c => (c.Perks & Perks.Discount) != 0).ToListAsync(Ct)).Select(c => c.Id)));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    [Trait("Requirement", "VAL-5")]
    public async Task Enums_stored_as_strings_compare_with_constants_and_parameters()
    {
        await using var db = Fixture.Shop();
        var pending = OrderStatus.Pending;
        OrderStatus? nothing = null;

        AssertSeq([1, 4, 6], Sorted((await db.Orders.Where(o => o.Status == OrderStatus.Paid).ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([3, 7], Sorted((await db.Orders.Where(o => o.Status == pending).ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([2, 3, 5, 7], Sorted((await db.Orders.Where(o => o.Status != OrderStatus.Paid).ToListAsync(Ct)).Select(o => o.Id)));
        Assert.Empty(await db.Orders.Where(o => o.Status == nothing).ToListAsync(Ct));
        Assert.Equal(OrderStatus.Cancelled, await db.Orders.Where(o => o.Id == 5).Select(o => o.Status).SingleAsync(Ct));
    }
}
