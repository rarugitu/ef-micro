using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Rarugitu.EfMicro.Query;

namespace Rarugitu.EfMicro.IntegrationTests.Queries;

/// <summary>
/// The query pipeline end to end on the library model (read-only: no test writes). Tenant 1 sees books 1, 2, 3, 4 and 6;
/// book 5 is soft-deleted and book 7 belongs to tenant 2. One abstract suite, run per provider (ARCHITECTURE.md §9).
/// </summary>
public abstract partial class LibraryQueryTests(ILibraryFixture fixture)
{
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected ILibraryFixture Fixture { get; } = fixture;

    protected LibraryContext Db(int tenantId = 1) => Fixture.CreateContext(tenantId);

    protected static List<int> Sorted(IEnumerable<int> values) => values.Order().ToList();

    private static string Shout(string value) => value.ToUpperInvariant() + "!";

    // ------------------------------------------------------------------ QRY-2 operators

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-9")]
    public async Task Where_with_captured_variables_literals_and_enums()
    {
        await using var db = Db();
        var minPrice = 6m;

        var ids = await db.Books.Where(b => b.Price > minPrice && b.Genre != Genre.History).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(Ct);

        Assert.Equal([1, 2, 6], ids);
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Select_entity_scalar_anonymous_dto_record_and_complex_shapes()
    {
        await using var db = Db();

        var dto = await db.Books.OrderBy(b => b.Id).Select(b => new BookDto { Id = b.Id, Title = b.Title, AuthorName = b.Author!.Name }).FirstAsync(Ct);
        var records = await db.Authors.OrderBy(a => a.Id).Select(a => new AuthorDto(a.Id, a.Name)).ToListAsync(Ct);
        var anonymous = await db.Books.Where(b => b.Id == 2).Select(b => new { b.Title, Doubled = b.Price * 2, b.Pages, Author = new { b.Author!.Name } }).SingleAsync(Ct);
        var contact = await db.Authors.Where(a => a.Id == 4).Select(a => a.Contact).SingleAsync(Ct);
        var emptyContact = await db.Authors.Where(a => a.Id == 2).Select(a => a.Contact).SingleAsync(Ct);
        var entity = await db.Authors.SingleAsync(a => a.Id == 1, Ct);

        Assert.Equal((1, "Alpha", "Alice"), (dto.Id, dto.Title, dto.AuthorName));
        Assert.Equal(new AuthorDto(5, LibraryData.UnicodeName), records[^1]);
        Assert.Equal(("Beta 100%", 40.00m, (int?)null, "Alice"), (anonymous.Title, anonymous.Doubled, anonymous.Pages, anonymous.Author.Name));
        Assert.Equal(new Contact { Email = "dan@example.com", Phone = "555" }, contact);
        Assert.Equal(new Contact(), emptyContact);
        Assert.Equal(("Alice", "PL", true, true, 4.5, new DateOnly(1970, 5, 1), "alice@example.com"), (entity.Name, entity.Country, entity.IsActive, entity.IsVip, entity.Rating!.Value, entity.Born!.Value, entity.Contact.Email));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task OrderBy_ThenBy_Skip_Take_and_paging_past_the_end()
    {
        await using var db = Db();
        var ordered = db.Books.OrderBy(b => b.AuthorId).ThenByDescending(b => b.Price).Select(b => b.Title);

        Assert.Equal(["Beta 100%", "Alpha", "Gamma_[x]", "Delta's", "Epsilon"], await ordered.ToListAsync(Ct));
        Assert.Equal(["Alpha", "Gamma_[x]"], await ordered.Skip(1).Take(2).ToListAsync(Ct));
        Assert.Empty(await ordered.Skip(100).Take(5).ToListAsync(Ct));
        Assert.Equal(5, await ordered.Skip(0).CountAsync(Ct));
        Assert.Equal(2, await ordered.Skip(3).Take(10).CountAsync(Ct));
    }

    [Theory]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-10")]
    [InlineData(0, 0, new int[0])]
    [InlineData(2, 0, new int[0])]
    [InlineData(1, 2, new[] { 2, 3 })]
    [InlineData(0, 1, new[] { 1 })]
    public async Task Take_zero_is_empty_with_and_without_Skip(int skip, int take, int[] expected)
    {
        await using var db = Db();

        // Visible books are 1, 2, 3, 4, 6, authors 1-5 and authors with books 1-3: the first pages agree for all three.
        // Skip(0) still renders OFFSET, so Take(0) meets FETCH on SQL Server. One plan serves every value (QRY-10).
        var books = db.Books.OrderBy(b => b.Id);
        var authors = db.Authors.OrderBy(a => a.Id);

        Assert.Equal(expected, await books.Skip(skip).Take(take).Select(b => b.Id).ToListAsync(Ct));
        Assert.Equal(expected.Length, await books.Skip(skip).Take(take).CountAsync(Ct));
        Assert.Equal(expected.Length > 0, await books.Skip(skip).Take(take).AnyAsync(Ct));
        Assert.Equal(new[] { 1, 2, 3, 4, 6 }.Take(take), await books.Take(take).Select(b => b.Id).ToListAsync(Ct));
        Assert.Equal(expected, (await authors.Skip(skip).Take(take).Include(a => a.Books).ToListAsync(Ct)).Select(a => a.Id));
        Assert.Equal(expected, (await authors.Skip(skip).Take(take).Include(a => a.Books).AsSplitQuery().ToListAsync(Ct)).Select(a => a.Id));
        Assert.Equal(expected, await db.Books.GroupBy(b => b.AuthorId).OrderBy(g => g.Key).Skip(skip).Take(take).Select(g => g.Key).ToListAsync(Ct));

        // A paged correlated subquery: authors 1, 2, 3 have 3, 1, 1 visible books.
        var bookCounts = new Dictionary<int, int> { [1] = 3, [2] = 1, [3] = 1 };
        Assert.Equal(
            take == 0 ? [] : bookCounts.Where(c => c.Value > skip).Select(c => c.Key),
            await authors.Where(a => a.Books.OrderBy(b => b.Id).Skip(skip).Take(take).Any()).Select(a => a.Id).ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-5")]
    public async Task Element_operators_follow_LINQ_semantics()
    {
        await using var db = Db();

        Assert.Equal("Sequence contains no elements", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.Books.FirstAsync(b => b.Price > 1000, Ct))).Message);
        Assert.Contains("more than one element", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.Books.SingleAsync(b => b.AuthorId == 1, Ct))).Message);
        Assert.Null(await db.Books.FirstOrDefaultAsync(b => b.Price > 1000, Ct));
        Assert.Equal("Delta's", (await db.Books.SingleOrDefaultAsync(b => b.Id == 4, Ct))!.Title);
        Assert.Equal("Beta 100%", (await db.Books.OrderBy(b => b.Price).LastAsync(Ct)).Title);
        Assert.Null(await db.Books.OrderBy(b => b.Id).LastOrDefaultAsync(b => b.Id > 100, Ct));
        Assert.Equal("Beta 100%", db.Books.OrderBy(b => b.Id).ElementAt(1).Title);
        Assert.Null(db.Books.OrderBy(b => b.Id).ElementAtOrDefault(50));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Aggregates_follow_EF_semantics_for_empty_sequences()
    {
        await using var db = Db();
        var none = db.Books.Where(b => b.Id < 0);

        Assert.Equal(57.87m, await db.Books.SumAsync(b => b.Price, Ct));
        Assert.Equal(0m, await none.SumAsync(b => b.Price, Ct));
        Assert.Equal(650, await db.Books.SumAsync(b => b.Pages, Ct));
        Assert.Equal(5.25m, await db.Books.MinAsync(b => b.Price, Ct));
        Assert.Equal(300, await db.Books.MaxAsync(b => b.Pages, Ct));
        Assert.Null(await none.MaxAsync(b => b.Pages, Ct));
        Assert.Equal("Sequence contains no elements", (await Assert.ThrowsAsync<InvalidOperationException>(() => none.MaxAsync(b => b.Price, Ct))).Message);
        Assert.Equal(162.5, await db.Books.AverageAsync(b => b.Pages, Ct));
        Assert.Equal(11.574m, await db.Books.AverageAsync(b => b.Price, Ct));
        Assert.Null(await none.AverageAsync(b => b.Pages, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => none.AverageAsync(b => b.Price, Ct));
        Assert.Equal(5, await db.Books.CountAsync(Ct));
        Assert.Equal(2L, await db.Books.LongCountAsync(b => b.Price > 12, Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-7")]
    public async Task Any_All_and_Distinct()
    {
        await using var db = Db();

        Assert.True(await db.Books.AnyAsync(b => b.Price > 15, Ct));
        Assert.False(await db.Books.AnyAsync(b => b.Price > 100, Ct));
        Assert.True(await db.Books.AllAsync(b => b.Price > 5, Ct));

        // Beta has no page count: null > 10 is false in C#, so All is false.
        Assert.False(await db.Books.AllAsync(b => b.Pages > 10, Ct));

        var countries = await db.Authors.Select(a => a.Country).Distinct().ToListAsync(Ct);
        Assert.Equal(4, countries.Count);
        Assert.Contains(null, countries);
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Joins_including_LeftJoin_RightJoin_and_GroupJoin()
    {
        await using var db = Db();

        var inner = await db.Books.Join(db.Authors, b => b.AuthorId, a => a.Id, (b, a) => new { b.Title, a.Name }).ToListAsync(Ct);
        var left = await db.Authors.LeftJoin(db.Books, a => a.Id, b => b.AuthorId, (a, b) => new { a.Name, BookId = b == null ? (int?)null : b.Id }).ToListAsync(Ct);
        var right = await db.Books.RightJoin(db.Authors, b => b.AuthorId, a => a.Id, (b, a) => new { a.Name, Title = b == null ? null : b.Title }).ToListAsync(Ct);
        var groupJoin = await (
            from a in db.Authors
            join b in db.Books on a.Id equals b.AuthorId into books
            from b in books.DefaultIfEmpty()
            select new { a.Id, Title = b == null ? null : b.Title }).ToListAsync(Ct);
        var counts = await db.Authors.GroupJoin(db.Books, a => a.Id, b => b.AuthorId, (a, books) => new { a.Id, Count = books.Count() }).OrderBy(x => x.Id).ToListAsync(Ct);

        Assert.Equal(5, inner.Count);
        Assert.Contains(inner, r => r is { Title: "Delta's", Name: "Bob" });
        Assert.Equal(7, left.Count);
        Assert.Null(Assert.Single(left, r => r.Name == "Dan").BookId);
        Assert.Equal([1, 2, 3], Sorted(left.Where(r => r.Name == "Alice").Select(r => r.BookId!.Value)));
        Assert.Equal(7, right.Count);
        Assert.Null(Assert.Single(right, r => r.Name == LibraryData.UnicodeName).Title);
        Assert.Equal(7, groupJoin.Count);
        Assert.Equal(2, groupJoin.Count(r => r.Title is null));
        Assert.Equal([3, 1, 1, 0, 0], counts.Select(c => c.Count));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "REL-2")]
    public async Task SelectMany_over_navigations_with_and_without_DefaultIfEmpty()
    {
        await using var db = Db();

        var titles = await db.Authors.SelectMany(a => a.Books).Select(b => b.Title).ToListAsync(Ct);
        var pairs = await db.Authors
            .SelectMany(a => a.Books.Where(b => b.Price > 6).DefaultIfEmpty(), (a, b) => new { a.Name, Title = b == null ? null : b.Title })
            .ToListAsync(Ct);

        Assert.Equal(5, titles.Count);
        Assert.Equal(6, pairs.Count);
        Assert.Equal(["Alpha", "Beta 100%"], pairs.Where(p => p.Name == "Alice").Select(p => p.Title!).Order());
        Assert.Null(Assert.Single(pairs, p => p.Name == "Dan").Title);
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task GroupBy_with_aggregates_composite_keys_and_having()
    {
        await using var db = Db();

        var byAuthor = await db.Books
            .GroupBy(b => b.AuthorId)
            .Select(g => new { g.Key, Count = g.Count(), Total = g.Sum(b => b.Price), Cheap = g.Count(b => b.Price < 10), MaxPages = g.Max(b => b.Pages) })
            .OrderBy(x => x.Key)
            .ToListAsync(Ct);
        var having = await db.Books.GroupBy(b => b.AuthorId).Where(g => g.Count() > 1).Select(g => g.Key).ToListAsync(Ct);
        var composite = await db.Books.GroupBy(b => new { b.AuthorId, b.IsAvailable }).Select(g => new { g.Key.AuthorId, g.Key.IsAvailable, Count = g.Count() }).ToListAsync(Ct);
        var byCountry = await db.Books.GroupBy(b => b.Author!.Country).Select(g => new { Country = g.Key, Count = g.Count() }).ToListAsync(Ct);

        Assert.Equal([(1, 3, 35.75m, 1, (int?)300), (2, 1, 15.00m, 0, 50), (3, 1, 7.12m, 1, 200)], byAuthor.Select(x => (x.Key, x.Count, x.Total, x.Cheap, x.MaxPages)));
        Assert.Equal([1], having);
        Assert.Equal(5, composite.Count);
        Assert.Contains(composite, g => g is { AuthorId: 1, IsAvailable: null, Count: 1 });
        Assert.Equal(3, byCountry.Single(g => g.Country == "PL").Count);
        Assert.Equal(1, byCountry.Single(g => g.Country == null).Count);
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Conditional_coalesce_casts_flags_and_bool_columns()
    {
        await using var db = Db();

        var beta = await db.Books.Where(b => b.Id == 2).Select(b => new
        {
            Size = b.Pages > 150 ? "long" : "short",
            Pages = b.Pages ?? -1,
            Available = b.IsAvailable ?? false,
            Whole = (int)b.Price,
            AsDouble = (double)b.Price,
        }).SingleAsync(Ct);

        Assert.Equal(("short", -1, false, 20, 20.0), (beta.Size, beta.Pages, beta.Available, beta.Whole, beta.AsDouble));
        Assert.Equal([3, 4], await db.Books.Where(b => b.Genre.HasFlag(Genre.History)).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(Ct));
        Assert.Equal([1, 3], await db.Books.Where(b => (b.Genre & Genre.Fiction) != 0).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(Ct));
        Assert.Equal([1, 2, 4, 5], await db.Authors.Where(a => a.IsActive).OrderBy(a => a.Id).Select(a => a.Id).ToListAsync(Ct));
        Assert.Equal([3], await db.Authors.Where(a => !a.IsActive).Select(a => a.Id).ToListAsync(Ct));
        Assert.Equal([1, 4], await db.Books.Where(b => b.IsAvailable == true).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync(Ct));
        Assert.Equal([false, true], await db.Authors.Where(a => a.Id <= 2).OrderBy(a => a.Id).Select(a => a.Rating == null).ToListAsync(Ct));
    }

    // ------------------------------------------------------------------ QRY-3

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public async Task Set_operations()
    {
        await using var db = Db();

        var union = await db.Books.Where(b => b.Price > 15).Select(b => b.Title).Union(db.Books.Where(b => b.Price < 6).Select(b => b.Title)).ToListAsync(Ct);
        var concat = await db.Books.Where(b => b.AuthorId == 1).Select(b => b.AuthorId).Concat(db.Books.Where(b => b.AuthorId == 1).Select(b => b.AuthorId)).CountAsync(Ct);
        var intersect = await db.Authors.Select(a => a.Id).Intersect(db.Books.Select(b => b.AuthorId)).ToListAsync(Ct);
        var except = await db.Authors.Select(a => a.Id).Except(db.Books.Select(b => b.AuthorId)).ToListAsync(Ct);
        var entities = await db.Books.Where(b => b.Id == 1).Union(db.Books.Where(b => b.Id <= 2)).OrderBy(b => b.Id).ToListAsync(Ct);

        Assert.Equal(["Beta 100%", "Gamma_[x]"], union.Order());
        Assert.Equal(6, concat);
        Assert.Equal([1, 2, 3], Sorted(intersect));
        Assert.Equal([4, 5], Sorted(except));
        Assert.Equal([1, 2], entities.Select(b => b.Id));
    }

    [Fact]
    [Trait("Requirement", "QRY-3")]
    [Trait("Requirement", "FLT-2")]
    public async Task Collection_projections_including_nested_and_empty_collections()
    {
        await using var db = Db();

        var authors = await db.Authors
            .OrderBy(a => a.Id)
            .Select(a => new { a.Name, Titles = a.Books.OrderBy(b => b.Title).Select(b => b.Title).ToList(), Count = a.Books.Count })
            .ToListAsync(Ct);
        var nested = await db.Authors
            .Where(a => a.Id == 1)
            .Select(a => new { a.Id, Books = a.Books.OrderBy(b => b.Id).Select(b => new { b.Title, Stars = b.Reviews.Select(r => r.Stars).ToList() }).ToList() })
            .SingleAsync(Ct);

        Assert.Equal(["Alpha", "Beta 100%", "Gamma_[x]"], authors[0].Titles);
        Assert.Equal(["Delta's"], authors[1].Titles);
        Assert.Empty(authors[3].Titles);
        Assert.Equal([3, 1, 1, 0, 0], authors.Select(a => a.Count));
        Assert.Equal(["Alpha", "Beta 100%", "Gamma_[x]"], nested.Books.Select(b => b.Title));
        Assert.Equal([3, 5], nested.Books[0].Stars.Order());
        Assert.Empty(nested.Books[2].Stars);
    }

    // ------------------------------------------------------------------ QRY-4

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task String_matching_escapes_wildcards_in_parameters()
    {
        await using var db = Db();
        var percent = "100%";
        var underscore = "_[x]";
        var quote = "'s";
        var suffix = "on";
        var empty = "";
        var wildcardOnly = "%";

        Assert.Equal([2], await BookIds(db.Books.Where(b => b.Title.Contains(percent))));
        Assert.Equal([3], await BookIds(db.Books.Where(b => b.Title.Contains(underscore))));
        Assert.Equal([4], await BookIds(db.Books.Where(b => b.Title.Contains(quote))));
        Assert.Equal([6], await BookIds(db.Books.Where(b => b.Title.EndsWith(suffix))));
        Assert.Equal([1], await BookIds(db.Books.Where(b => b.Title.StartsWith("Al"))));
        Assert.Equal([2], await BookIds(db.Books.Where(b => b.Title.EndsWith("0%"))));
        Assert.Equal([1, 2, 3, 4, 6], await BookIds(db.Books.Where(b => b.Title.Contains(empty))));
        Assert.Equal([2], await BookIds(db.Books.Where(b => b.Title.Contains(wildcardOnly))));
        Assert.Equal([4], Sorted(await db.Authors.Where(a => a.Name.Contains(a.Country!)).Select(a => a.Id).ToListAsync(Ct)));
        Assert.Equal([4], Sorted(await db.Authors.Where(a => a.Name.StartsWith(a.Country!)).Select(a => a.Id).ToListAsync(Ct)));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task String_functions_and_unicode()
    {
        await using var db = Db();
        var unicode = LibraryData.UnicodeName;
        var cjk = "名前";

        var alice = await db.Authors.Where(a => a.Id == 1).Select(a => new
        {
            Upper = a.Name.ToUpper(),
            Lower = a.Name.ToLower(),
            a.Name.Length,
            Sub = a.Name.Substring(1, 3),
            Tail = a.Name.Substring(2),
            Index = a.Name.IndexOf("ice"),
            Replaced = a.Name.Replace("li", "LI"),
            Trimmed = ("  " + a.Name + " ").Trim(),
            Label = a.Name + " (" + a.Country + ")",
        }).SingleAsync(Ct);
        var bobLabel = await db.Authors.Where(a => a.Id == 2).Select(a => a.Name + " (" + a.Country + ") #" + a.Id).SingleAsync(Ct);

        Assert.Equal(("ALICE", "alice", 5, "lic", "ice", 2, "ALIce", "Alice", "Alice (PL)"), (alice.Upper, alice.Lower, alice.Length, alice.Sub, alice.Tail, alice.Index, alice.Replaced, alice.Trimmed, alice.Label));
        Assert.Equal("Bob () #2", bobLabel);
        Assert.Equal([2], await db.Authors.Where(a => string.IsNullOrEmpty(a.Country)).Select(a => a.Id).ToListAsync(Ct));
        Assert.Equal([2], await db.Authors.Where(a => string.IsNullOrWhiteSpace(a.Country)).Select(a => a.Id).ToListAsync(Ct));
        Assert.Equal(5, (await db.Authors.SingleAsync(a => a.Name == unicode, Ct)).Id);
        Assert.Equal([5], await db.Authors.Where(a => a.Name.Contains(cjk)).Select(a => a.Id).ToListAsync(Ct));
        Assert.Equal(unicode, await db.Authors.Where(a => a.Id == 5).Select(a => a.Name).SingleAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task Math_functions_and_decimal_precision()
    {
        await using var db = Db();

        var epsilon = await db.Books.Where(b => b.Id == 6).Select(b => new
        {
            Abs = Math.Abs(-b.Price),
            Round = Math.Round(b.Price, 1),
            Floor = Math.Floor(b.Price),
            Ceiling = Math.Ceiling(b.Price),
            Max = Math.Max(b.Price, 6m),
            Min = Math.Min(b.Price, 6m),
            Third = b.Price / 3,
        }).SingleAsync(Ct);

        Assert.Equal((7.12m, 7.1m, 7m, 8m, 7.12m, 6m), (epsilon.Abs, epsilon.Round, epsilon.Floor, epsilon.Ceiling, epsilon.Max, epsilon.Min));
        Assert.Equal(2.373m, Math.Round(epsilon.Third, 3));
        Assert.Equal([6], await db.Books.Where(b => Math.Round(b.Price) == 7).Select(b => b.Id).ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    [Trait("Requirement", "MAP-9")]
    public async Task Date_and_time_members_and_arithmetic()
    {
        await using var db = Db();
        var cutoff = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var since = new DateTimeOffset(2021, 2, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal([1], await BookIds(db.Books.Where(b => b.PublishedAt.Year == 2020)));
        Assert.Equal([2], await BookIds(db.Books.Where(b => b.PublishedAt.Month == 6)));
        Assert.Equal([2, 4], await BookIds(db.Books.Where(b => b.PublishedAt > cutoff)));
        Assert.Equal([4], await BookIds(db.Books.Where(b => b.PublishedAt.AddDays(10) > new DateTime(2022, 11, 15, 0, 0, 0, DateTimeKind.Utc))));
        Assert.Equal([3], await BookIds(db.Books.Where(b => b.PublishedAt.AddMonths(1).Month == 4)));
        var gamma = await db.Books.Where(b => b.Id == 3).Select(b => new { b.PublishedAt.Day, b.PublishedAt.Hour, b.PublishedAt.Minute, b.PublishedAt.DayOfYear }).SingleAsync(Ct);
        Assert.Equal((3, 12, 30, 62), (gamma.Day, gamma.Hour, gamma.Minute, gamma.DayOfYear));

        var alpha = await db.Books.SingleAsync(b => b.Id == 1, Ct);
        Assert.Equal(new DateTime(2020, 1, 15, 10, 0, 0), alpha.PublishedAt);
        if (Fixture.Provider == ProviderKind.PostgreSql)
        {
            Assert.Equal(DateTimeKind.Utc, alpha.PublishedAt.Kind);
        }

        Assert.Equal([2, 3, 4], Sorted(await db.Reviews.Where(r => r.CreatedAt >= since && r.Id <= 4).Select(r => r.Id).ToListAsync(Ct)));
        Assert.Equal([1], await db.Authors.Where(a => a.Born < new DateOnly(1980, 1, 1)).Select(a => a.Id).ToListAsync(Ct));
        Assert.Equal([3], await db.Authors.Where(a => a.Born!.Value.Month == 12).Select(a => a.Id).ToListAsync(Ct));

        var day = new DateOnly(2024, 2, 29);
        var ev = await db.Events.SingleAsync(e => e.Day == day && e.Day.Year == 2024 && e.At.Hour == 13 && e.At.Minute == 45 && e.Starts.Minute == 45 && e.Id == LibraryData.EventId, Ct);
        Assert.Equal((new TimeOnly(13, 45, 30), TimeSpan.FromMinutes(90), new DateTimeOffset(2024, 2, 29, 13, 45, 30, TimeSpan.Zero)), (ev.At, ev.Duration, ev.Starts));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task DateTimeOffset_parameters_compare_by_instant()
    {
        await using var db = Db();

        // 02:00+02:00 on Feb 1 is 00:00 UTC; PostgreSQL receives the same instant in UTC (Npgsql accepts only offset 0).
        var since = new DateTimeOffset(2021, 2, 1, 2, 0, 0, TimeSpan.FromHours(2));

        Assert.Equal([2, 3, 4], Sorted(await db.Reviews.Where(r => r.CreatedAt >= since && r.Id <= 4).Select(r => r.Id).ToListAsync(Ct)));
        Assert.Equal([2], await db.Reviews.Where(r => r.CreatedAt == since).Select(r => r.Id).ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-4")]
    public async Task Like_function_with_and_without_escape_and_client_use_throws()
    {
        await using var db = Db();
        var pattern = "%li%";

        Assert.Equal([1], await db.Authors.Where(a => MicroFunctions.Like(a.Name, pattern)).Select(a => a.Id).ToListAsync(Ct));
        Assert.Equal([2], await BookIds(db.Books.Where(b => MicroFunctions.Like(b.Title, "%100!%", "!"))));
        Assert.Throws<InvalidOperationException>(() => MicroFunctions.Like("abc", "a%"));
    }

    // ------------------------------------------------------------------ QRY-5

    [Fact]
    [Trait("Requirement", "QRY-5")]
    public async Task Async_terminals_streaming_and_sync_enumeration()
    {
        await using var db = Db();

        var dictionary = await db.Authors.ToDictionaryAsync(a => a.Id, a => a.Name, Ct);
        var array = await db.Books.OrderBy(b => b.Id).Select(b => b.Id).ToArrayAsync(Ct);
        var streamed = new List<int>();
        await foreach (var book in db.Books.OrderBy(b => b.Id).AsAsyncEnumerable().WithCancellation(Ct))
        {
            streamed.Add(book.Id);
        }

        var sync = db.Books.OrderBy(b => b.Id).Select(b => b.Id).ToList();

        Assert.Equal("Carol", dictionary[3]);
        Assert.Equal([1, 2, 3, 4, 6], array);
        Assert.Equal(array, streamed);
        Assert.Equal(array, sync);
        Assert.Equal(5, db.Books.Count());
        Assert.True(await db.Books.Select(b => b.Id).ContainsAsync(4, Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-5")]
    public async Task Cancellation_is_honored()
    {
        await using var db = Db();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.Books.ToListAsync(cancelled.Token));
    }

    // ------------------------------------------------------------------ QRY-7

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public async Task Negated_comparisons_between_nullable_columns_follow_CSharp()
    {
        await using var db = Db();

        // Country vs Name: only Dan matches; Bob's null country is "not equal" in C#.
        Assert.Equal([1, 2, 3, 5], await AuthorIds(db.Authors.Where(a => !(a.Country == a.Name))));
        Assert.Equal([1, 2, 3, 5], await AuthorIds(db.Authors.Where(a => a.Country != a.Name)));
        Assert.Equal([4], await AuthorIds(db.Authors.Where(a => !(a.Country != a.Name))));

        // Country vs Contact.Phone: both null only for Bob (equal in C#), exactly one null elsewhere.
        Assert.Equal([1, 3, 4, 5], await AuthorIds(db.Authors.Where(a => !(a.Country == a.Contact.Phone))));
        Assert.Equal([1, 3, 4, 5], await AuthorIds(db.Authors.Where(a => a.Country != a.Contact.Phone)));
        Assert.Equal([2], await AuthorIds(db.Authors.Where(a => a.Country == a.Contact.Phone)));
        Assert.Equal([2], await AuthorIds(db.Authors.Where(a => !(a.Country != a.Contact.Phone))));
    }

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public async Task Negated_nullable_bools_and_De_Morgan_combinations_include_null_rows()
    {
        await using var db = Db();

        Assert.Equal([2, 3, 6], await BookIds(db.Books.Where(b => !(b.IsAvailable == true))));
        Assert.Equal([2, 3, 6], await BookIds(db.Books.Where(b => b.IsAvailable != true)));
        Assert.Equal([1, 2, 4, 6], await BookIds(db.Books.Where(b => b.IsAvailable != false)));
        Assert.Equal([2, 6], await BookIds(db.Books.Where(b => b.IsAvailable == null)));
        Assert.Equal([2, 3, 4], await AuthorIds(db.Authors.Where(a => !(a.Country == "PL" && a.Rating > 4))));
        Assert.Equal([2, 3, 4], await AuthorIds(db.Authors.Where(a => a.Country != "PL" || !(a.Rating > 4))));
        Assert.Equal([1, 5], await AuthorIds(db.Authors.Where(a => !(a.Country != "PL" || a.Rating <= 4))));
        Assert.Equal([2], await BookIds(db.Books.Where(b => !(b.Pages > 10))));
        Assert.Equal([2, 4], await BookIds(db.Books.Where(b => !(b.Pages > 60 || b.Price < 6))));
    }

    [Fact]
    [Trait("Requirement", "QRY-7")]
    public async Task Null_parameters_and_null_comparisons()
    {
        await using var db = Db();
        string? none = null;
        string? pl = "PL";

        Assert.Equal([2], await AuthorIds(db.Authors.Where(a => a.Country == none)));
        Assert.Equal([1, 3, 4, 5], await AuthorIds(db.Authors.Where(a => a.Country != none)));
        Assert.Equal([2, 3, 4], await AuthorIds(db.Authors.Where(a => a.Country != pl)));
        Assert.Equal([2], await AuthorIds(db.Authors.Where(a => a.Rating == null)));
        Assert.Equal([2, 5], await AuthorIds(db.Authors.Where(a => a.Contact.Email == null && a.Contact.Phone == null)));
    }

    [Fact]
    [Trait("Requirement", "QRY-7")]
    [Trait("Requirement", "VAL-5")]
    public async Task Bools_with_a_value_converter_work_as_predicates_and_values()
    {
        await using var db = Db();

        Assert.Equal([1, 3], await AuthorIds(db.Authors.Where(a => a.IsVip)));
        Assert.Equal([2, 4, 5], await AuthorIds(db.Authors.Where(a => !a.IsVip)));
        Assert.Equal([1, 2, 4, 5], await AuthorIds(db.Authors.Where(a => a.IsVip && a.IsActive || !a.IsVip)));
        Assert.Equal([1, 3], await AuthorIds(db.Authors.Where(a => a.IsVip == true)));

        var values = await db.Authors.OrderBy(a => a.Id).Select(a => new { a.IsVip, Both = a.IsVip && a.IsActive, Label = a.IsVip ? "vip" : "regular" }).ToListAsync(Ct);
        Assert.Equal([true, false, true, false, false], values.Select(v => v.IsVip));
        Assert.Equal([true, false, false, false, false], values.Select(v => v.Both));
        Assert.Equal("vip", values[2].Label);
    }

    [Fact]
    [Trait("Requirement", "VAL-1")]
    [Trait("Requirement", "QRY-7")]
    public async Task Complex_types_in_predicates_and_comparisons()
    {
        await using var db = Db();
        var dan = new Contact { Email = "dan@example.com", Phone = "555" };

        Assert.Equal([4], await AuthorIds(db.Authors.Where(a => a.Contact.Email == "dan@example.com")));
        Assert.Equal([4], await AuthorIds(db.Authors.Where(a => a.Contact == dan)));
        Assert.Equal([2, 5], await AuthorIds(db.Authors.Where(a => a.Contact == null)));
        Assert.Equal([1, 3, 4], await AuthorIds(db.Authors.Where(a => a.Contact != null)));
    }

    // ------------------------------------------------------------------ QRY-8, QRY-9, QRY-10, CTX-4

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public async Task Client_evaluation_only_in_the_final_projection()
    {
        await using var db = Db();

        var shouted = await db.Authors.AllowClientEvaluation().OrderBy(a => a.Id).Select(a => Shout(a.Name)).FirstAsync(Ct);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Authors.AllowClientEvaluation().Where(a => Shout(a.Name) == "ALICE!").ToListAsync(Ct));

        Assert.Equal("ALICE!", shouted);
        Assert.Contains("could not be translated to SQL", error.Message);
        Assert.Contains("Shout", error.Message);
    }

    [Fact]
    [Trait("Requirement", "QRY-9")]
    [Trait("Requirement", "QRY-7")]
    public async Task Contains_on_local_arrays_lists_and_empty_or_null_containing_collections()
    {
        await using var db = Db();
        var ids = new[] { 1, 3 };
        var list = new List<int> { 2, 4 };
        var empty = Array.Empty<int>();
        var countries = new[] { "PL", null };

        // C# 14 binds array.Contains to MemoryExtensions.Contains(ReadOnlySpan<T>, T).
        Assert.Equal([1, 3], await AuthorIds(db.Authors.Where(a => ids.Contains(a.Id))));
        Assert.Equal([2, 4], await AuthorIds(db.Authors.Where(a => list.Contains(a.Id))));
        Assert.Equal([1, 3, 5], await AuthorIds(db.Authors.Where(a => !list.Contains(a.Id))));
        Assert.Empty(await AuthorIds(db.Authors.Where(a => empty.Contains(a.Id))));
        Assert.Equal([1, 2, 3, 4, 5], await AuthorIds(db.Authors.Where(a => !empty.Contains(a.Id))));
        Assert.Equal([1, 2, 5], await AuthorIds(db.Authors.Where(a => countries.Contains(a.Country))));
        Assert.Equal([3, 4], await AuthorIds(db.Authors.Where(a => !countries.Contains(a.Country))));
        Assert.Equal([1, 5], await AuthorIds(db.Authors.Where(a => new[] { "PL", "XX" }.Contains(a.Country))));
    }

    [Fact]
    [Trait("Requirement", "QRY-9")]
    public async Task Contains_with_thousands_of_values()
    {
        await using var db = Db();
        var many = Enumerable.Range(1, 5000).ToArray();
        var manyStrings = Enumerable.Range(0, 3000).Select(i => "name" + i).Append("Carol").ToList();

        Assert.Equal([1, 2, 3, 4, 5], await AuthorIds(db.Authors.Where(a => many.Contains(a.Id))));
        Assert.Equal([3], await AuthorIds(db.Authors.Where(a => manyStrings.Contains(a.Name))));
        Assert.Empty(await AuthorIds(db.Authors.Where(a => !many.Contains(a.Id))));
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    [Trait("Requirement", "FLT-3")]
    public async Task Plans_are_reused_for_different_values_and_contexts()
    {
        // A context type of its own: its plan cache is not shared with tests running in parallel.
        await using var db = new PlanCacheProbeContext(Fixture.CreateOptions());
        await using var other = new PlanCacheProbeContext(Fixture.CreateOptions()) { TenantId = 2 };
        var pipeline = (QueryPipeline)db.Services.QueryPipeline;

        _ = await Cheap(db, 1);
        var plans = pipeline.CompiledPlanCount;
        var two = await Cheap(db, 10);
        var mine = await db.Books.Where(b => b.Price > 0).Take(10).Select(b => b.Id).ToListAsync(Ct);
        var theirs = await other.Books.Where(b => b.Price > 0).Take(10).Select(b => b.Id).ToListAsync(Ct);
        var theirsCheap = await Cheap(other, 0);

        Assert.Equal([1, 2, 4], two.Select(b => b.Id).Order());
        Assert.Equal(5, mine.Count);
        Assert.Equal([7], theirs);
        Assert.Equal([7], theirsCheap.Select(b => b.Id));
        Assert.Equal(plans + 1, pipeline.CompiledPlanCount);

        // Captured values are parameters: only the shape (and parameter names) select the plan.
        static Task<List<Book>> Cheap(LibraryContext context, int minPrice)
            => context.Books.Where(b => b.Price > minPrice).OrderBy(b => b.Id).Take(minPrice + 5).ToListAsync(Ct);
    }

    [Fact]
    [Trait("Requirement", "CTX-4")]
    public async Task Concurrent_queries_on_one_context()
    {
        await using var db = Db();

        var books = db.Books.Include(b => b.Reviews).ToListAsync(Ct);
        var authors = db.Authors.CountAsync(Ct);
        var tags = db.Tags.Select(t => t.Label).ToListAsync(Ct);
        var sum = db.Books.SumAsync(b => b.Price, Ct);
        await Task.WhenAll(books, authors, tags, sum);

        Assert.Equal(5, (await books).Count);
        Assert.Equal(5, await authors);
        Assert.Equal(3, (await tags).Count);
        Assert.Equal(57.87m, await sum);
    }

    [Fact]
    [Trait("Requirement", "QRY-6")]
    [Trait("Requirement", "FLT-2")]
    public async Task FindAsync_applies_query_filters()
    {
        await using var db = Db();
        await using var other = Db(tenantId: 2);

        Assert.Equal("Alpha", (await db.Books.FindAsync([1], Ct))!.Title);
        Assert.Null(await db.Books.FindAsync([5], Ct));
        Assert.Null(await db.Books.FindAsync([7], Ct));
        Assert.Equal("Other tenant", (await other.Books.FindAsync([7], Ct))!.Title);
        Assert.NotNull(await db.BookTags.FindAsync([1, 2], Ct));
    }

    protected static async Task<List<int>> AuthorIds(IQueryable<Author> query) => Sorted(await query.Select(a => a.Id).ToListAsync(Ct));

    protected static async Task<List<int>> BookIds(IQueryable<Book> query) => Sorted(await query.Select(b => b.Id).ToListAsync(Ct));
}

public sealed class PlanCacheProbeContext(MicroContextOptions options) : LibraryContext(options);

[Collection(LibraryPostgreSqlCollection.Name)]
public sealed class PostgreSqlLibraryQueryTests(LibraryPostgreSqlFixture fixture) : LibraryQueryTests(fixture);

[Collection(LibrarySqlServerCollection.Name)]
public sealed class SqlServerLibraryQueryTests(LibrarySqlServerFixture fixture) : LibraryQueryTests(fixture);
