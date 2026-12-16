namespace Rarugitu.EfMicro.IntegrationTests.Queries;

/// <summary>
/// ExecuteUpdate/ExecuteDelete (WRT-5) on their own database. Each test works in its own tenant, so the Tenant filter
/// (FLT-2, FLT-3) keeps the tests apart; soft-deleted rows check that every query filter applies.
/// </summary>
public abstract class LibraryWriteTests(ILibraryFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<Book>> ArrangeBooksAsync(LibraryContext db, params (decimal Price, bool Deleted)[] books)
    {
        var result = new List<Book>();
        foreach (var (price, deleted) in books)
        {
            var book = new Book { AuthorId = 1, Title = "w" + price, Price = price, IsDeleted = deleted, TenantId = db.TenantId, PublishedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
            await db.Books.InsertAsync(book, Ct);
            result.Add(book);
        }

        return result;
    }

    private static Task<List<Book>> AllBooksAsync(LibraryContext db)
        => db.Books.IgnoreQueryFilters(["SoftDelete"]).OrderBy(b => b.Price).ToListAsync(Ct);

    [Fact]
    [Trait("Requirement", "WRT-5")]
    [Trait("Requirement", "FLT-2")]
    public async Task ExecuteUpdate_with_values_and_row_expressions_skips_filtered_rows()
    {
        await using var db = fixture.CreateContext(tenantId: 101);
        await ArrangeBooksAsync(db, (10m, false), (20m, false), (30m, true));
        var title = "updated";

        var affected = await db.Books.Where(b => b.Price >= 20).ExecuteUpdateAsync(s => s.SetProperty(b => b.Price, b => b.Price * 2).SetProperty(b => b.Title, title), Ct);

        Assert.Equal(1, affected);
        var books = await AllBooksAsync(db);
        Assert.Equal([10m, 30m, 40m], books.Select(b => b.Price));
        Assert.Equal(["w10", "w30", "updated"], books.Select(b => b.Title));
    }

    [Fact]
    [Trait("Requirement", "WRT-5")]
    [Trait("Requirement", "REL-2")]
    public async Task ExecuteUpdate_with_navigations_in_predicate_and_values()
    {
        await using var db = fixture.CreateContext(tenantId: 102);
        var author = new Author { Name = "Writer 102", Country = "NO", IsActive = true };
        await db.Authors.InsertAsync(author, Ct);
        foreach (var price in new[] { 1m, 2m })
        {
            await db.Books.InsertAsync(new Book { AuthorId = author.Id, Title = "t" + price, Price = price, TenantId = 102, PublishedAt = DateTime.UtcNow }, Ct);
        }

        var affected = await db.Books.Where(b => b.Author!.Country == "NO").ExecuteUpdateAsync(s => s.SetProperty(b => b.Title, b => b.Author!.Name + ": " + b.Title), Ct);

        Assert.Equal(2, affected);
        Assert.Equal(["Writer 102: t1", "Writer 102: t2"], (await AllBooksAsync(db)).Select(b => b.Title));
    }

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public async Task ExecuteDelete_with_ordering_and_Take_deletes_exactly_those_rows()
    {
        await using var db = fixture.CreateContext(tenantId: 103);
        await ArrangeBooksAsync(db, (5m, false), (1m, false), (4m, false), (2m, false), (3m, false));

        var affected = await db.Books.OrderBy(b => b.Price).Take(2).ExecuteDeleteAsync(Ct);

        Assert.Equal(2, affected);
        Assert.Equal([3m, 4m, 5m], (await AllBooksAsync(db)).Select(b => b.Price));
    }

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public async Task ExecuteUpdate_and_ExecuteDelete_with_Take_zero_affect_nothing()
    {
        await using var db = fixture.CreateContext(tenantId: 108);
        await ArrangeBooksAsync(db, (1m, false), (2m, false), (3m, false));
        var (skip, take) = (1, 0);

        Assert.Equal(0, await db.Books.OrderBy(b => b.Price).Skip(skip).Take(take).ExecuteUpdateAsync(s => s.SetProperty(b => b.Title, "x"), Ct));
        Assert.Equal(0, await db.Books.OrderBy(b => b.Price).Skip(skip).Take(take).ExecuteDeleteAsync(Ct));
        Assert.Equal(0, await db.Books.OrderBy(b => b.Price).Take(take).ExecuteDeleteAsync(Ct));
        Assert.Equal(["w1", "w2", "w3"], (await AllBooksAsync(db)).Select(b => b.Title));

        take = 1;
        Assert.Equal(1, await db.Books.OrderBy(b => b.Price).Skip(skip).Take(take).ExecuteDeleteAsync(Ct));
        Assert.Equal([1m, 3m], (await AllBooksAsync(db)).Select(b => b.Price));
    }

    [Fact]
    [Trait("Requirement", "WRT-5")]
    [Trait("Requirement", "FLT-2")]
    [Trait("Requirement", "FLT-4")]
    public async Task ExecuteDelete_applies_query_filters_unless_ignored()
    {
        await using var db = fixture.CreateContext(tenantId: 104);
        await using var other = fixture.CreateContext(tenantId: 105);
        await ArrangeBooksAsync(db, (1m, false), (2m, false), (3m, true));
        await ArrangeBooksAsync(other, (4m, false));

        Assert.Equal(2, await db.Books.ExecuteDeleteAsync(Ct));
        Assert.Equal([3m], (await AllBooksAsync(db)).Select(b => b.Price));
        Assert.Equal(1, await db.Books.IgnoreQueryFilters(["SoftDelete"]).ExecuteDeleteAsync(Ct));
        Assert.Empty(await AllBooksAsync(db));
        Assert.Single(await AllBooksAsync(other));
    }

    [Fact]
    [Trait("Requirement", "WRT-5")]
    [Trait("Requirement", "VAL-1")]
    [Trait("Requirement", "VAL-5")]
    public async Task ExecuteUpdate_sets_complex_type_members_and_converted_values()
    {
        await using var db = fixture.CreateContext();
        var name = "Writer " + Guid.NewGuid().ToString("N")[..8];
        await db.Authors.InsertAsync(new Author { Name = name, IsVip = false, Contact = new Contact { Email = "old@example.com" } }, Ct);

        var affected = await db.Authors
            .Where(a => a.Name == name && !a.IsVip)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.IsVip, true).SetProperty(a => a.Contact.Phone, a => a.Contact.Email).SetProperty(a => a.Contact.Email, "new@example.com"), Ct);

        Assert.Equal(1, affected);
        var author = await db.Authors.SingleAsync(a => a.Name == name, Ct);
        Assert.True(author.IsVip);
        Assert.Equal(new Contact { Email = "new@example.com", Phone = "old@example.com" }, author.Contact);
        Assert.Equal(1, await db.Authors.Where(a => a.Name == name && a.IsVip).CountAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public async Task ExecuteDelete_on_a_composite_key_with_Take()
    {
        await using var db = fixture.CreateContext(tenantId: 106);
        var book = (await ArrangeBooksAsync(db, (1m, false)))[0];
        await db.BookTags.InsertAsync(new BookTag { BookId = book.Id, TagId = 1 }, Ct);
        await db.BookTags.InsertAsync(new BookTag { BookId = book.Id, TagId = 3 }, Ct);

        var affected = await db.BookTags.Where(t => t.BookId == book.Id).OrderByDescending(t => t.TagId).Take(1).ExecuteDeleteAsync(Ct);

        Assert.Equal(1, affected);
        Assert.Equal([1], await db.BookTags.Where(t => t.BookId == book.Id).Select(t => t.TagId).ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "WRT-5")]
    [Trait("Requirement", "QRY-8")]
    public async Task Untranslatable_writes_fail_with_clear_errors()
    {
        await using var db = fixture.CreateContext(tenantId: 107);

        var projection = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Books.Select(b => b.Title).ExecuteDeleteAsync(Ct));
        var navigation = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.Books.ExecuteUpdateAsync(s => s.SetProperty(b => b.Author!.Name, "x"), Ct));

        Assert.Contains("ExecuteDelete", projection.Message);
        Assert.Contains("SetProperty", navigation.Message);
    }
}

[Collection(LibraryWritePostgreSqlCollection.Name)]
public sealed class PostgreSqlLibraryWriteTests(LibraryWritePostgreSqlFixture fixture) : LibraryWriteTests(fixture);

[Collection(LibraryWriteSqlServerCollection.Name)]
public sealed class SqlServerLibraryWriteTests(LibraryWriteSqlServerFixture fixture) : LibraryWriteTests(fixture);
