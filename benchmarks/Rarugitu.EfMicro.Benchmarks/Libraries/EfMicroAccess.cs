using EfMicro.Benchmarks.Infrastructure;
using EfMicro.Benchmarks.Model;
using Rarugitu.EfMicro;

namespace EfMicro.Benchmarks.Libraries;

/// <summary>The EF Micro context; the source generator is referenced, as it ships in the package.</summary>
public sealed class EfMicroBenchContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<Product> Products { get; set; } = null!;

    public MicroSet<InsertedProduct> InsertedProducts { get; set; } = null!;

    public MicroSet<Blog> Blogs { get; set; } = null!;

    public MicroSet<Post> Posts { get; set; } = null!;

    public static MicroContextOptions CreateOptions(BenchmarkProvider provider)
        => provider.ConfigureEfMicro(new MicroContextOptionsBuilder<EfMicroBenchContext>()).Options;
}

/// <summary>EF Micro's dynamic LINQ path (warm plan cache). EF Micro has no precompiled queries yet.</summary>
public sealed class EfMicroAccess(BenchmarkProvider provider) : IDataAccess
{
    private readonly EfMicroBenchContext _db = new(EfMicroBenchContext.CreateOptions(provider));

    public Task<Product?> GetProductAsync(int id)
        => _db.Products.FirstOrDefaultAsync(p => p.Id == id);

    public Task<List<Product>> GetProductsAsync(string category, decimal minPrice, int take)
        => _db.Products
            .Where(p => p.Category == category && p.Price >= minPrice)
            .OrderBy(p => p.Id)
            .Take(take)
            .ToListAsync();

    public Task<List<ProductDto>> GetProductDtosAsync(string category, decimal minPrice, int take)
        => _db.Products
            .Where(p => p.Category == category && p.Price >= minPrice)
            .OrderBy(p => p.Id)
            .Take(take)
            .Select(p => new ProductDto { Id = p.Id, Name = p.Name, Price = p.Price })
            .ToListAsync();

    public Task<List<Blog>> GetBlogsWithPostsAsync(int maxBlogId)
        => _db.Blogs
            .Where(b => b.Id <= maxBlogId)
            .OrderBy(b => b.Id)
            .Include(b => b.Posts)
            .ToListAsync();

    public Task<int> CountProductsAsync(decimal minPrice)
        => _db.Products.CountAsync(p => p.IsActive && p.Price >= minPrice);

    public Task InsertAsync(InsertedProduct product) => _db.InsertedProducts.InsertAsync(product);

    public Task InsertRangeAsync(List<InsertedProduct> products) => _db.InsertedProducts.InsertRangeAsync(products);

    public ValueTask DisposeAsync() => _db.DisposeAsync();
}
