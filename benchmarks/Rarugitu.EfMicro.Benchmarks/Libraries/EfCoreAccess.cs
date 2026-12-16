using EfMicro.Benchmarks.Infrastructure;
using EfMicro.Benchmarks.Model;
using Microsoft.EntityFrameworkCore;

namespace EfMicro.Benchmarks.Libraries;

/// <summary>The EF Core 10 context, without a compiled model.</summary>
public sealed class EfCoreBenchContext(DbContextOptions<EfCoreBenchContext> options) : DbContext(options)
{
    public DbSet<Product> Products { get; set; } = null!;

    public DbSet<InsertedProduct> InsertedProducts { get; set; } = null!;

    public DbSet<Blog> Blogs { get; set; } = null!;

    public DbSet<Post> Posts { get; set; } = null!;

    public static DbContextOptions<EfCoreBenchContext> CreateOptions(BenchmarkProvider provider)
        => (DbContextOptions<EfCoreBenchContext>)provider.ConfigureEfCore(new DbContextOptionsBuilder<EfCoreBenchContext>()).Options;
}

/// <summary>
/// EF Core 10 with <c>AsNoTracking</c> queries (dynamic LINQ, warm query cache). Writes use <c>Add</c>/<c>AddRange</c> +
/// <c>SaveChangesAsync</c> on a reused context whose change tracker is cleared afterwards (cheaper for EF Core than a
/// new context per write).
/// </summary>
public sealed class EfCoreAccess(BenchmarkProvider provider) : IDataAccess
{
    private readonly EfCoreBenchContext _db = new(EfCoreBenchContext.CreateOptions(provider));

    public Task<Product?> GetProductAsync(int id)
        => _db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);

    public Task<List<Product>> GetProductsAsync(string category, decimal minPrice, int take)
        => _db.Products.AsNoTracking()
            .Where(p => p.Category == category && p.Price >= minPrice)
            .OrderBy(p => p.Id)
            .Take(take)
            .ToListAsync();

    public Task<List<ProductDto>> GetProductDtosAsync(string category, decimal minPrice, int take)
        => _db.Products.AsNoTracking()
            .Where(p => p.Category == category && p.Price >= minPrice)
            .OrderBy(p => p.Id)
            .Take(take)
            .Select(p => new ProductDto { Id = p.Id, Name = p.Name, Price = p.Price })
            .ToListAsync();

    /// <summary>EF Core's default single query (a LEFT JOIN ordered by blog id), the same SQL as Dapper's.</summary>
    public Task<List<Blog>> GetBlogsWithPostsAsync(int maxBlogId)
        => _db.Blogs.AsNoTracking()
            .Where(b => b.Id <= maxBlogId)
            .OrderBy(b => b.Id)
            .Include(b => b.Posts)
            .ToListAsync();

    public Task<int> CountProductsAsync(decimal minPrice)
        => _db.Products.CountAsync(p => p.IsActive && p.Price >= minPrice);

    public async Task InsertAsync(InsertedProduct product)
    {
        _db.InsertedProducts.Add(product);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public async Task InsertRangeAsync(List<InsertedProduct> products)
    {
        _db.InsertedProducts.AddRange(products);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();
}
