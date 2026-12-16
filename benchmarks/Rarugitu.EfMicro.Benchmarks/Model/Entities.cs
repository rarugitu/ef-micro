namespace EfMicro.Benchmarks.Model;

// One set of plain classes shared by every library. Each library maps them to the same tables (see SchemaSql in the
// provider) through its own configuration: EF Micro and EF Core by convention, linq2db by fluent mapping, Dapper by
// column names.

public sealed class Product
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public string? Category { get; set; }

    public decimal Price { get; set; }

    public int Stock { get; set; }

    public bool IsActive { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>Same columns as <see cref="Product"/>, in its own table so write benchmarks don't change the query data.</summary>
public sealed class InsertedProduct
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public string? Category { get; set; }

    public decimal Price { get; set; }

    public int Stock { get; set; }

    public bool IsActive { get; set; }

    public DateTime CreatedAt { get; set; }

    public static InsertedProduct Create(int i) => new()
    {
        Name = "New product " + i,
        Category = "Category " + (i % 10),
        Price = 10.5m + i % 100,
        Stock = i % 50,
        IsActive = true,
        CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
    };
}

public sealed class ProductDto
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public decimal Price { get; set; }
}

public sealed class Blog
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public string Url { get; set; } = "";

    public List<Post> Posts { get; set; } = [];
}

public sealed class Post
{
    public int Id { get; set; }

    public int BlogId { get; set; }

    public string Title { get; set; } = "";

    public string Content { get; set; } = "";
}

/// <summary>Query arguments shared by every library, so all of them read the same rows.</summary>
public static class QueryArgs
{
    /// <summary>Number of seeded products; single-row lookups cycle through ids 1..ProductCount.</summary>
    public const int ProductCount = 10_000;

    public const int BlogCount = 2_000;

    public const int PostsPerBlog = 5;

    /// <summary>1,000 products per category; with <see cref="MinPrice"/> about 900 match, and the list takes 100.</summary>
    public const string Category = "Category 3";

    public const decimal MinPrice = 100m;

    public const int Take = 100;

    /// <summary>Include scenario: blogs 1..20, five posts each.</summary>
    public const int MaxBlogId = 20;

    public const int InsertRangeCount = 1_000;
}
