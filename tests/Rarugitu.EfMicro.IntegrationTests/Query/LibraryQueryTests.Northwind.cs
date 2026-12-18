using System.Linq.Expressions;

namespace Rarugitu.EfMicro.IntegrationTests.Queries;

/// <summary>Bugs and gaps found by EF Core's Northwind query tests (tests/Rarugitu.EfMicro.NorthwindTests).</summary>
public abstract partial class LibraryQueryTests
{
    // ------------------------------------------------------------------ subqueries

    [Fact]
    [Trait("Requirement", "QRY-1")]
    public async Task A_subquery_without_outer_references_is_part_of_the_statement_and_reads_its_navigations()
    {
        await using var db = Db();

        var query = db.Books.Where(b => b.Author!.Name == db.Books.OrderByDescending(x => x.Id).First().Author!.Name);
        var byEntity = await db.Books.Where(b => b.Author == db.Authors.OrderBy(a => a.Id).First()).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(Ct);
        var projected = await db.Authors.OrderBy(a => a.Id).Select(a => new { a.Id, Total = db.Books.Count(), First = db.Books.OrderBy(b => b.Id).First() }).ToListAsync(Ct);

        Assert.Equal([6], await query.Select(b => b.Id).ToListAsync(Ct));
        Assert.Equal(2, query.ToQueryString().Split("SELECT").Length - 1);
        Assert.Equal([1, 2, 3], byEntity);
        Assert.Equal(5, projected.Count);
        Assert.All(projected, p => Assert.Equal((5, "Alpha"), (p.Total, p.First.Title)));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task A_missing_single_result_is_null_or_the_default_of_its_type()
    {
        await using var db = Db();

        var rows = await db.Authors.OrderBy(a => a.Id).Select(a => new
        {
            Number = a.Books.OrderBy(b => b.Id).Select(b => b.Id).FirstOrDefault(),
            Anonymous = a.Books.OrderBy(b => b.Id).Select(b => new { b.Pages }).FirstOrDefault(),
        }).ToListAsync(Ct);
        var without = await db.Authors.Where(a => a.Books.Select(b => new { b.Id }).FirstOrDefault() == null).OrderBy(a => a.Id).Select(a => a.Id).ToListAsync(Ct);
        var zero = await db.Authors.Where(a => a.Books.Select(b => b.Id).FirstOrDefault() == 0).OrderBy(a => a.Id).Select(a => a.Id).ToListAsync(Ct);

        Assert.Equal([1, 4, 6, 0, 0], rows.Select(r => r.Number));
        Assert.Equal([false, false, false, true, true], rows.Select(r => r.Anonymous is null));
        Assert.Equal([4, 5], without);
        Assert.Equal([4, 5], zero);
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task DefaultIfEmpty_gives_a_missing_element_not_the_outer_value()
    {
        await using var db = Db();

        var names = await (from a in db.Authors from name in a.Books.Select(b => a.Name).DefaultIfEmpty() where a.Id >= 3 orderby a.Id select name).ToListAsync(Ct);
        var pairs = await (from a in db.Authors
                           from x in a.Books.Select(b => new { b.Pages }).DefaultIfEmpty()
                           where a.Id >= 3
                           orderby a.Id
                           select new { a.Id, Missing = x == null }).ToListAsync(Ct);

        Assert.Equal(["Carol", null, null], names);
        Assert.Equal([(3, false), (4, true), (5, true)], pairs.Select(p => (p.Id, p.Missing)));
        Assert.Null(Assert.Single(await db.Books.Where(b => b.Id == -1).DefaultIfEmpty().ToListAsync(Ct)));
        Assert.Null(Assert.Single(await db.Books.Where(b => b.Id == -1).Select(b => "x").DefaultIfEmpty().ToListAsync(Ct)));
        Assert.Equal(0, await db.Books.Where(b => b.Id == -1).Select(b => b.Id).DefaultIfEmpty().MaxAsync(Ct));
    }

    // ------------------------------------------------------------------ parameters

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public async Task Captured_values_that_short_circuiting_skips_are_not_evaluated()
    {
        await using var db = Db();
        foreach (var (min, expected) in new (int?, int[])[] { (null, [1, 2, 3, 4, 6]), (150, [1, 2, 3, 6]), (null, [1, 2, 3, 4, 6]) })
        {
            Assert.Equal(expected, Sorted(await db.Books.Where(b => b.Id < 3 || min == null || b.Pages > min.Value).Select(b => b.Id).ToListAsync(Ct)));
        }

        foreach (var (min, expected) in new (int?, int[])[] { (150, [3, 6]), (null, []), (150, [3, 6]) })
        {
            Assert.Equal(expected, Sorted(await db.Books.Where(b => b.Id > 2 && min.HasValue && b.Pages > min.Value).Select(b => b.Id).ToListAsync(Ct)));
        }

        Book? none = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Books.Where(b => b.Id < 3 || b.Title == none!.Title).ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public async Task A_captured_predicate_inside_a_query_is_part_of_the_query()
    {
        await using var db = Db();
        Expression<Func<Book, bool>> cheap = b => b.Price < 8m;
        Expression<Func<Book, bool>> expensive = b => b.Price > 14m;

        Assert.Equal([1, 3], await Authors(cheap));
        Assert.Equal([1, 2], await Authors(expensive));
        Assert.Equal([1, 3], await Authors(cheap));

        Task<List<int>> Authors(Expression<Func<Book, bool>> predicate)
            => db.Authors.Where(a => a.Books.AsQueryable().Any(predicate)).OrderBy(a => a.Id).Select(a => a.Id).ToListAsync(Ct);
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task A_captured_number_is_concatenated_as_text()
    {
        await using var db = Db();
        var n = 10;

        Assert.Equal("10Alpha10", await db.Books.Where(b => n + b.Title + n == "10Alpha10").Select(b => n + b.Title + n).SingleAsync(Ct));
    }

    // ------------------------------------------------------------------ equality and Contains

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public async Task Equals_of_different_types_is_false_as_in_CSharp()
    {
        await using var db = Db();
        long one = 1;
        long? onePage = 100;

        Assert.Empty(await db.Books.Where(b => b.Id.Equals(one)).ToListAsync(Ct));
        Assert.Equal([1], await db.Books.Where(b => b.Id == one).Select(b => b.Id).ToListAsync(Ct));
        Assert.Empty(await db.Books.Where(b => b.Pages.Equals(onePage)).ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Entities_are_joined_ordered_and_searched_by_key()
    {
        await using var db = Db();
        var book = new Book { Id = 1, Title = "" };
        List<Author> authors = [new() { Id = 2, Name = "" }, new() { Id = 3, Name = "" }];

        Assert.Equal(5, await db.Books.Join(db.Authors, b => b.Author, a => a, (b, a) => b.Id).CountAsync(Ct));
        Assert.Equal([6, 4, 3, 2, 1], await db.Books.OrderByDescending(b => b).Select(b => b.Id).ToListAsync(Ct));
        Assert.Equal([4, 6], await db.Books.Where(b => authors.Contains(b.Author!)).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(Ct));
        Assert.Equal([2], await db.Authors.Where(a => a.Books.Contains(db.Books.First(b => b.Id == 4))).Select(a => a.Id).ToListAsync(Ct));
        Assert.True(await db.Books.ContainsAsync(book, Ct));
        book.Id = 99;
        Assert.False(await db.Books.ContainsAsync(book, Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Constants_in_composite_join_keys_are_compared_with_their_counterpart()
    {
        await using var db = Db();

        var same = await db.Books.Join(db.Authors, b => new { Id = b.AuthorId, K = 1 }, a => new { a.Id, K = 1 }, (b, a) => b.Id).CountAsync(Ct);
        var crossed = await db.Books.Join(db.Authors, b => new { X = b.AuthorId, Y = 2 }, a => new { X = 1, Y = a.Id }, (b, a) => new { b.Id, a.Name }).OrderBy(x => x.Id).ToListAsync(Ct);

        Assert.Equal(5, same);
        Assert.Equal([(1, "Bob"), (2, "Bob"), (3, "Bob")], crossed.Select(x => (x.Id, x.Name)));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Any_and_All_over_a_local_list_are_membership_tests()
    {
        await using var db = Db();
        List<int> ids = [1, 4];

        Assert.Equal([1, 4], await db.Books.Where(b => ids.Any(id => id == b.Id)).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(Ct));
        Assert.Equal([2, 3, 6], await db.Books.Where(b => ids.All(id => id != b.Id)).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(Ct));
        Assert.Equal([2, 3, 6], await db.Books.Where(b => ids.All(id => !id.Equals(b.Id))).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(Ct));
    }

    // ------------------------------------------------------------------ Include

    [Fact]
    [Trait("Requirement", "REL-3")]
    public async Task ThenInclude_applies_to_a_projected_collection()
    {
        await using var db = Db();
        var reviews = await db.Reviews.Where(r => r.Book!.AuthorId == 1).CountAsync(Ct);

        var author = await db.Authors.Include(a => a.Books).ThenInclude(b => b.Reviews).Where(a => a.Id == 1).Select(a => new { a.Id, Books = a.Books.ToList() }).SingleAsync(Ct);

        Assert.NotEqual(0, reviews);
        Assert.Equal(reviews, author.Books.Sum(b => b.Reviews.Count));
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    public async Task Set_operations_reject_different_includes()
    {
        await using var db = Db();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Books.Union(db.Books.Include(b => b.Reviews)).ToListAsync(Ct));

        Assert.Contains("both sides of a set operation must include the same navigations", error.Message);
        Assert.Equal(5, (await db.Books.Include(b => b.Reviews).Union(db.Books.Include(b => b.Reviews)).ToListAsync(Ct)).Count);
    }

    // ------------------------------------------------------------------ GroupBy

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Aggregates_over_distinct_values_and_computed_group_keys_in_subqueries()
    {
        await using var db = Db();
        var all = await db.Books.ToListAsync(Ct);

        var averages = await db.Books.GroupBy(b => b.TenantId).Select(g => new { All = g.Select(b => b.AuthorId).Distinct().Average(), Any = g.Count() }).SingleAsync(Ct);
        var groups = await db.Books.GroupBy(b => b.Id % 2).Select(g => new { g.Key, Count = g.Count() })
            .Select(x => new { x.Key, x.Count, Again = db.Books.Count(b => b.Id % 2 == x.Key) }).OrderBy(x => x.Key).ToListAsync(Ct);
        var collections = await db.Books.GroupBy(b => b.Id % 2).Select(g => g.Key).Select(k => new { k, Books = db.Books.Where(b => b.Id % 2 == k).ToList() }).ToListAsync(Ct);
        var nested = await db.Authors.Select(a => new { a.Id, Cheap = a.Books.Where(b => b.Price < 18m) })
            .Select(x => new { x.Id, Any = x.Cheap.Any(), Names = x.Cheap.GroupBy(b => b.Author!.Name).Count() }).OrderBy(x => x.Id).ToListAsync(Ct);

        Assert.Equal(all.Select(b => b.AuthorId).Distinct().Average(), averages.All);
        Assert.Equal([(0, 3, 3), (1, 2, 2)], groups.Select(g => (g.Key, g.Count, g.Again)));
        Assert.Equal([2, 3], Sorted(collections.Select(c => c.Books.Count)));
        Assert.Equal([(1, true, 1), (2, true, 1), (3, true, 1), (4, false, 0), (5, false, 0)], nested.Select(n => (n.Id, n.Any, n.Names)));
        Assert.True(await db.Books.GroupBy(b => b.AuthorId).AllAsync(g => g.Count() > 0, Ct));
        Assert.False(await db.Books.GroupBy(b => b.AuthorId).AllAsync(g => g.Count() > 1, Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Groups_by_a_value_of_a_subquery()
    {
        await using var db = Db();

        var groups = await db.Books.GroupBy(b => db.Authors.Where(a => a.Id == b.AuthorId).Select(a => a.Name).FirstOrDefault())
            .Select(g => new { g.Key, Count = g.Count(), Ids = g.Sum(b => b.Id) }).OrderBy(g => g.Key).ToListAsync(Ct);

        Assert.Equal([("Alice", 3, 6), ("Bob", 1, 4), ("Carol", 1, 6)], groups.Select(g => (g.Key!, g.Count, g.Ids)));
    }

    // ------------------------------------------------------------------ literals, ORDER BY and CASE

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Number_literals_keep_their_type()
    {
        await using var db = Db();
        var first = db.Books.OrderBy(b => b.Id);

        Assert.Equal([(byte)1, (byte)2], await first.Take(2).Select(b => b.Id == 1 ? (byte)1 : (byte)2).ToListAsync(Ct));
        Assert.Equal([(short)1, (short)2], await first.Take(2).Select(b => b.Id == 1 ? (short)1 : (short)2).ToListAsync(Ct));
        Assert.Equal([1L, 2L], await first.Take(2).Select(b => b.Id == 1 ? 1L : 2L).ToListAsync(Ct));
        Assert.Equal([1L, null], await first.Take(2).Select(b => b.Id == 1 ? 1L : (long?)null).ToListAsync(Ct));
        Assert.Equal(5L, await db.Books.SumAsync(b => 1L, Ct));
        Assert.Equal(2L, await db.Books.SumAsync(b => b.Id < 3 ? 1L : 0L, Ct));
        Assert.Equal([2L, 3L], (await db.Books.GroupBy(b => b.Id % 2 == 0 ? 1L : 2L).Select(g => g.Sum(b => 1L)).ToListAsync(Ct)).Order());
        Assert.Equal(57.87f, await db.Books.SumAsync(b => (float)b.Price, Ct), 0.01f);
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Orderings_by_a_constant_or_twice_by_the_same_value()
    {
        await using var db = Db();
        int[] none = [];
        int[] some = [4];
        var flag = 1;

        Assert.Equal([1, 2, 3, 4, 6], await Ids(db.Books.OrderBy(b => none.Contains(b.Id)).ThenBy(b => b.Id)));
        Assert.Equal([4, 1, 2, 3, 6], await Ids(db.Books.OrderByDescending(b => some.Contains(b.Id)).ThenBy(b => b.Id)));
        Assert.Equal([1, 2, 3, 4, 6], await Ids(db.Books.OrderBy(b => flag == 1 ? 1 : 2).ThenBy(b => b.Id).ThenByDescending(b => b.Id)));
        Assert.Equal([3, 4], await Ids(db.Books.OrderBy(b => b.Title.Length * 0).ThenBy(b => b.Id).ThenBy(b => b.Id).Skip(2).Take(2)));
        Assert.Equal(3, (await Ids(db.Books.OrderBy(b => none.Contains(b.Id)).Skip(2))).Count);

        Task<List<int>> Ids(IQueryable<Book> query) => query.Select(b => b.Id).ToListAsync(Ct);
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Conditions_nested_more_than_ten_levels()
    {
        await using var db = Db();

        var names = await db.Books.OrderBy(b => b.Id).Select(b =>
            b.Id == 11 ? "a" : b.Id == 12 ? "b" : b.Id == 13 ? "c" : b.Id == 14 ? "d" : b.Id == 15 ? "e" : b.Id == 16 ? "f"
            : b.Id == 17 ? "g" : b.Id == 18 ? "h" : b.Id == 19 ? "i" : b.Id == 20 ? "j" : b.Id == 6 ? "k" : b.Id == 1 ? "l" : b.Title).ToListAsync(Ct);

        Assert.Equal(["l", "Beta 100%", "Gamma_[x]", "Delta's", "k"], names);
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task IndexOf_of_a_missing_text_is_null()
    {
        await using var db = Db();
        var empty = "";

        Assert.Equal([0, null], await db.Authors.OrderBy(a => a.Id).Take(2).Select(a => (int?)a.Country!.IndexOf("")).ToListAsync(Ct));
        Assert.Equal([0, null], await db.Authors.OrderBy(a => a.Id).Take(2).Select(a => (int?)a.Country!.IndexOf(empty)).ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task A_canceled_token_stops_the_query_before_it_connects()
    {
        await using var db = Db();

        await Assert.ThrowsAsync<OperationCanceledException>(() => db.Books.ToListAsync(new CancellationToken(canceled: true)));
        await Assert.ThrowsAsync<OperationCanceledException>(() => db.Books.CountAsync(new CancellationToken(canceled: true)));
    }
}
