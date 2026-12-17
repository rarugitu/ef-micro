// The queries that load two collections in one statement do so deliberately (REL-5 warning tests).
#pragma warning disable EFM1004

using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.Diagnostics;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Queries;

/// <summary>Navigations, Include, identity resolution, split queries and filters (REL, FLT).</summary>
public abstract partial class LibraryQueryTests
{
    [Fact]
    [Trait("Requirement", "REL-2")]
    [Trait("Requirement", "FLT-2")]
    public async Task Navigations_in_where_select_orderby_and_aggregates()
    {
        await using var db = Db();

        var alices = await db.Books
            .Where(b => b.Author!.Country == "PL")
            .OrderBy(b => b.Author!.Name).ThenBy(b => b.Id)
            .Select(b => new { b.Title, b.Author!.Name })
            .ToListAsync(Ct);
        var reviewsOfAlice = await db.Reviews.CountAsync(r => r.Book!.Author!.Name == "Alice", Ct);

        // Review 5 is on a soft-deleted book and review 6 on another tenant's book: Review.Book is required, so the
        // reviews of filtered-out books are filtered out too (INNER JOIN, as in EF Core; Q-8).
        var reviewTitles = await db.Reviews.OrderBy(r => r.Id).Select(r => r.Book!.Title).ToListAsync(Ct);
        var totals = await db.Authors.OrderBy(a => a.Id).Select(a => new { a.Id, Total = a.Books.Sum(b => b.Price), Max = a.Books.Max(b => (decimal?)b.Price) }).ToListAsync(Ct);

        Assert.Equal(["Alpha", "Beta 100%", "Gamma_[x]"], alices.Select(a => a.Title));
        Assert.All(alices, a => Assert.Equal("Alice", a.Name));
        Assert.Equal(3, reviewsOfAlice);
        Assert.Equal(new string?[] { "Alpha", "Alpha", "Beta 100%", "Delta's" }, reviewTitles);
        Assert.Equal([35.75m, 15.00m, 7.12m, 0m, 0m], totals.Select(t => t.Total));
        Assert.Null(totals[3].Max);
        Assert.Equal([1, 2, 3], await AuthorIds(db.Authors.Where(a => a.Books.Count >= 1)));
        Assert.Equal([4, 5], await AuthorIds(db.Authors.Where(a => !a.Books.Any())));
        Assert.Equal([2, 3, 4, 5], await AuthorIds(db.Authors.Where(a => a.Books.All(b => b.Price > 6))));
        Assert.Equal([1], await AuthorIds(db.Authors.Where(a => a.Books.Any(b => b.Reviews.Any(r => r.Stars == 5)))));
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    [Trait("Requirement", "REL-4")]
    [Trait("Requirement", "FLT-2")]
    public async Task Include_collections_with_inverse_fixup_and_empty_collections()
    {
        await using var db = Db();

        var authors = await db.Authors.Include(a => a.Books).ThenInclude(b => b.Reviews).OrderBy(a => a.Id).ToListAsync(Ct);

        var alice = authors[0];
        Assert.Equal(["Alpha", "Beta 100%", "Gamma_[x]"], alice.Books.Select(b => b.Title).Order());
        Assert.All(alice.Books, b => Assert.Same(alice, b.Author));
        var alpha = alice.Books.Single(b => b.Id == 1);
        Assert.Equal([3, 5], alpha.Reviews.Select(r => r.Stars).Order());
        Assert.All(alpha.Reviews, r => Assert.Same(alpha, r.Book));
        Assert.Empty(alice.Books.Single(b => b.Id == 3).Reviews);
        Assert.Equal(["Delta's"], authors[1].Books.Select(b => b.Title));
        Assert.NotNull(authors[3].Books);
        Assert.Empty(authors[3].Books);
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    [Trait("Requirement", "REL-4")]
    public async Task Include_references_resolves_identities_within_one_query_only()
    {
        await using var db = Db();

        var books = await db.Books.Include(b => b.Author).Where(b => b.AuthorId == 1).OrderBy(b => b.Id).ToListAsync(Ct);
        var again = await db.Books.Include(b => b.Author).Where(b => b.AuthorId == 1).OrderBy(b => b.Id).ToListAsync(Ct);

        Assert.Equal(3, books.Count);
        Assert.Same(books[0].Author, books[1].Author);
        Assert.Same(books[0].Author, books[2].Author);
        Assert.Equal(["Alpha", "Beta 100%", "Gamma_[x]"], books[0].Author!.Books.Select(b => b.Title).Order());
        Assert.NotSame(books[0], again[0]);
        Assert.NotSame(books[0].Author, again[0].Author);
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    [Trait("Requirement", "REL-7")]
    public async Task Branching_and_deep_ThenInclude_including_many_to_many()
    {
        await using var db = Db();

        var books = await db.Books
            .Include(b => b.Reviews)
            .Include(b => b.Tags).ThenInclude(t => t.Tag)
            .Include(b => b.Author)
            .OrderBy(b => b.Id)
            .ToListAsync(Ct);
        var reviews = await db.Reviews.Include(r => r.Book).ThenInclude(b => b!.Author).OrderBy(r => r.Id).ToListAsync(Ct);

        Assert.Equal(["classic", "new"], books[0].Tags.Select(t => t.Tag!.Label).Order());
        Assert.Equal(2, books[0].Reviews.Count);
        Assert.Equal(["classic"], books[2].Tags.Select(t => t.Tag!.Label));
        Assert.Empty(books[2].Reviews);
        Assert.Same(books[0].Tags.Single(t => t.TagId == 1).Tag, books[2].Tags.Single().Tag);
        Assert.Equal("Alice", reviews[0].Book!.Author!.Name);
        Assert.Same(reviews[0].Book, reviews[1].Book);

        // Reviews 5 and 6 are on filtered-out books: the required navigation filters them out (Q-8).
        Assert.Equal([1, 2, 3, 4], reviews.Select(r => r.Id));
        Assert.All(reviews, r => Assert.NotNull(r.Book));
    }

    [Fact]
    [Trait("Requirement", "REL-7")]
    public async Task Many_to_many_through_the_join_entity_in_queries()
    {
        await using var db = Db();

        var alphaTags = await db.Tags.Where(t => t.Books.Any(bt => bt.Book!.Title == "Alpha")).Select(t => t.Label).ToListAsync(Ct);
        var classicTitles = await db.Tags
            .Where(t => t.Label == "classic")
            .SelectMany(t => t.Books.Where(bt => bt.Book != null).Select(bt => bt.Book!.Title))
            .ToListAsync(Ct);
        var unused = await db.Tags.Where(t => !t.Books.Any()).Select(t => t.Label).SingleAsync(Ct);

        Assert.Equal(["classic", "new"], alphaTags.Order());
        Assert.Equal(["Alpha", "Gamma_[x]"], classicTitles.Order());
        Assert.Equal("unused", unused);
    }

    [Fact]
    [Trait("Requirement", "REL-5")]
    [Trait("Requirement", "REL-5a")]
    public async Task Split_queries_match_single_queries_and_multiple_collections_warn()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs));
        await using var db = Fixture.CreateContext(loggerFactory: loggerFactory);

        var single = await db.Authors.Include(a => a.Books).ThenInclude(b => b.Reviews).OrderBy(a => a.Id).ToListAsync(Ct);
        var warnings = logs.Messages.Count(m => m.EventId.Id == MicroEventId.MultipleCollectionIncludeWarning.Id);
        var split = await db.Authors.Include(a => a.Books).ThenInclude(b => b.Reviews).AsSplitQuery().OrderBy(a => a.Id).ToListAsync(Ct);
        _ = await db.Authors.Include(a => a.Books).ToListAsync(Ct);

        // Collection projections are not Includes: REL-5 warns only for 2+ collection Includes in one statement.
        var nested = await db.Authors.OrderBy(a => a.Id)
            .Select(a => new { a.Id, Books = a.Books.OrderBy(b => b.Id).Select(b => new { b.Id, Stars = b.Reviews.Select(r => r.Stars).ToList() }).ToList() })
            .ToListAsync(Ct);
        Assert.Equal(2, nested[0].Books[0].Stars.Count);

        Assert.Equal(1, warnings);
        Assert.Contains("AsSplitQuery()", logs.Messages.First(m => m.EventId.Id == MicroEventId.MultipleCollectionIncludeWarning.Id).Message);
        Assert.Equal(1, logs.Messages.Count(m => m.EventId.Id == MicroEventId.MultipleCollectionIncludeWarning.Id));
        Assert.Equal(Shape(single), Shape(split));
        Assert.All(split[0].Books, b => Assert.Same(split[0], b.Author));

        static string Shape(List<Author> authors)
            => string.Join(";", authors.Select(a => a.Id + ":" + string.Join(",", a.Books.OrderBy(b => b.Id).Select(b => b.Id + "[" + string.Join(",", b.Reviews.Select(r => r.Id).Order()) + "]"))));
    }

    [Fact]
    [Trait("Requirement", "REL-5a")]
    [Trait("Requirement", "REL-3")]
    public async Task Root_paging_with_collection_include_pages_parents_not_rows()
    {
        await using var db = Db();

        var single = await db.Authors.OrderBy(a => a.Name).Skip(1).Take(2).Include(a => a.Books).ToListAsync(Ct);
        var split = await db.Authors.OrderBy(a => a.Name).Skip(1).Take(2).Include(a => a.Books).AsSplitQuery().ToListAsync(Ct);
        var first = await db.Authors.OrderBy(a => a.Id).Include(a => a.Books).FirstAsync(Ct);

        Assert.Equal(["Bob", "Carol"], single.Select(a => a.Name));
        Assert.Equal(["Delta's"], single[0].Books.Select(b => b.Title));
        Assert.Equal(["Epsilon"], single[1].Books.Select(b => b.Title));
        Assert.Equal(single.Select(a => a.Books.Count), split.Select(a => a.Books.Count));
        Assert.Equal(3, first.Books.Count);
    }

    [Fact]
    [Trait("Requirement", "REL-6")]
    public async Task Filtered_include_with_where_order_and_take()
    {
        await using var db = Db();

        var authors = await db.Authors
            .Include(a => a.Books.Where(b => b.Price > 6).OrderByDescending(b => b.Price).Take(2))
            .OrderBy(a => a.Id)
            .ToListAsync(Ct);
        var split = await db.Authors
            .Include(a => a.Books.Where(b => b.Price > 6).OrderByDescending(b => b.Price).Take(2))
            .AsSplitQuery()
            .OrderBy(a => a.Id)
            .ToListAsync(Ct);

        Assert.Equal(["Beta 100%", "Alpha"], authors[0].Books.Select(b => b.Title));
        Assert.Equal(["Delta's"], authors[1].Books.Select(b => b.Title));
        Assert.Equal(["Beta 100%", "Alpha"], split[0].Books.Select(b => b.Title));
    }

    [Fact]
    [Trait("Requirement", "FLT-1")]
    [Trait("Requirement", "FLT-4")]
    public async Task IgnoreQueryFilters_all_or_by_name()
    {
        await using var db = Db();

        Assert.Equal(7, await db.Books.IgnoreQueryFilters().CountAsync(Ct));
        Assert.Equal(6, await db.Books.IgnoreQueryFilters(["SoftDelete"]).CountAsync(Ct));
        Assert.Equal([1, 2, 3, 4, 6, 7], await BookIds(db.Books.IgnoreQueryFilters(["Tenant"])));
        Assert.Equal(2, (await db.Authors.Include(a => a.Books).IgnoreQueryFilters().SingleAsync(a => a.Id == 2, Ct)).Books.Count);
        Assert.Equal(["Deleted"], await db.Reviews.IgnoreQueryFilters().Where(r => r.Id == 5).Select(r => r.Book!.Title).ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "FLT-2")]
    [Trait("Requirement", "FLT-3")]
    public async Task Filters_apply_in_navigations_includes_and_subqueries_per_context()
    {
        await using var db = Db();
        await using var other = Db(tenantId: 2);

        Assert.Single((await db.Authors.Include(a => a.Books).SingleAsync(a => a.Id == 3, Ct)).Books);
        Assert.Single((await other.Authors.Include(a => a.Books).SingleAsync(a => a.Id == 3, Ct)).Books);
        Assert.Equal("Other tenant", (await other.Authors.Include(a => a.Books).SingleAsync(a => a.Id == 3, Ct)).Books[0].Title);
        Assert.Equal([0, 0, 1, 0, 0], (await other.Authors.OrderBy(a => a.Id).Select(a => a.Books.Count).ToListAsync(Ct)));
        Assert.Equal([3, 1, 1, 0, 0], (await db.Authors.OrderBy(a => a.Id).Select(a => a.Books.Count).ToListAsync(Ct)));
        Assert.Equal([1, 2, 3, 4], Sorted(await db.Reviews.Where(r => r.Book != null).Select(r => r.Id).ToListAsync(Ct)));
        Assert.Equal([6], Sorted(await other.Reviews.Where(r => r.Book != null).Select(r => r.Id).ToListAsync(Ct)));
    }
}
