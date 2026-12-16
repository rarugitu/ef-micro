using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.IntegrationTests.Queries;

[Flags]
public enum Genre
{
    None = 0,
    Fiction = 1,
    Science = 2,
    History = 4,
}

public class Author
{
    public int Id { get; set; }

    [MaxLength(100)]
    public required string Name { get; set; }

    public string? Country { get; set; }

    public bool IsActive { get; set; }

    /// <summary>Stored as an int through a bool → int converter (VAL-5, QRY-7).</summary>
    public bool IsVip { get; set; }

    public double? Rating { get; set; }

    public DateOnly? Born { get; set; }

    public Contact Contact { get; set; } = new();

    public List<Book> Books { get; set; } = [];
}

[ComplexType]
public record Contact
{
    public string? Email { get; init; }

    public string? Phone { get; init; }
}

public class Book
{
    public int Id { get; set; }

    public int AuthorId { get; set; }

    public Author? Author { get; set; }

    [MaxLength(200)]
    public required string Title { get; set; }

    [Precision(10, 2)]
    public decimal Price { get; set; }

    public int? Pages { get; set; }

    public bool? IsAvailable { get; set; }

    public Genre Genre { get; set; }

    public DateTime PublishedAt { get; set; }

    public bool IsDeleted { get; set; }

    public int TenantId { get; set; }

    public List<Review> Reviews { get; set; } = [];

    public List<BookTag> Tags { get; set; } = [];
}

public class Review
{
    public int Id { get; set; }

    public int BookId { get; set; }

    public Book? Book { get; set; }

    public int Stars { get; set; }

    public string? Comment { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public class Tag
{
    public int Id { get; set; }

    public required string Label { get; set; }

    public List<BookTag> Books { get; set; } = [];
}

[PrimaryKey(nameof(BookId), nameof(TagId))]
public class BookTag
{
    public int BookId { get; set; }

    public Book? Book { get; set; }

    public int TagId { get; set; }

    public Tag? Tag { get; set; }
}

public class Event
{
    public Guid Id { get; set; }

    public DateOnly Day { get; set; }

    public TimeOnly At { get; set; }

    public DateTimeOffset Starts { get; set; }

    public TimeSpan Duration { get; set; }
}

public sealed record AuthorDto(int Id, string Name);

public sealed class BookDto
{
    public int Id { get; set; }

    public string Title { get; set; } = "";

    public string? AuthorName { get; set; }
}

/// <summary>
/// The query suite's model: navigations at three levels, a many-to-many join entity, filters with a context member
/// (FLT-3), a converted bool, nullable bools and complex types, flags enums and date/time types.
/// </summary>
public class LibraryContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<Author> Authors { get; set; } = null!;

    public MicroSet<Book> Books { get; set; } = null!;

    public MicroSet<Review> Reviews { get; set; } = null!;

    public MicroSet<Tag> Tags { get; set; } = null!;

    public MicroSet<BookTag> BookTags { get; set; } = null!;

    public MicroSet<Event> Events { get; set; } = null!;

    /// <summary>The tenant of the Tenant filter, a parameter evaluated per context instance (FLT-3).</summary>
    public int TenantId { get; set; } = 1;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Author>().Property(a => a.IsVip).HasConversion(new ValueConverter<bool, int>(v => v ? 1 : 0, v => v == 1));
        modelBuilder.Entity<Book>(book =>
        {
            book.HasQueryFilter("SoftDelete", b => !b.IsDeleted);
            book.HasQueryFilter("Tenant", b => b.TenantId == TenantId, applyToWrites: true);
        });
    }
}

/// <summary>The seed data both schema scripts insert (ids are assigned in this order).</summary>
public static class LibraryData
{
    public static readonly Guid EventId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    /// <summary>Authors 1..5: Alice, Bob, Carol, Dan, and a unicode name (4 and 5 have no books).</summary>
    public const string UnicodeName = "Zoë 名前 ünï";
}
