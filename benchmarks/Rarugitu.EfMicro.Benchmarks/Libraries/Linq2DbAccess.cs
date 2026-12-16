using EfMicro.Benchmarks.Infrastructure;
using EfMicro.Benchmarks.Model;
using LinqToDB;
using LinqToDB.Async;
using LinqToDB.Data;
using LinqToDB.Mapping;

namespace EfMicro.Benchmarks.Libraries;

/// <summary>
/// linq2db 6 with fluent mapping. One <see cref="DataConnection"/> per operation (it holds its connection open until
/// disposed). Include is <c>LoadWith</c>, which linq2db runs as a second query for the children (two round trips).
/// InsertRange is <c>BulkCopyAsync</c> with <see cref="BulkCopyType.MultipleRows"/> (multi-row INSERT statements, no
/// identity read-back); Insert is <c>InsertWithInt32IdentityAsync</c> (reads the identity back).
/// </summary>
public sealed class Linq2DbAccess : IDataAccess
{
    private static readonly MappingSchema Mapping = CreateMapping();
    private static readonly BulkCopyOptions MultipleRows = new() { BulkCopyType = BulkCopyType.MultipleRows };

    private readonly DataOptions _options;

    public Linq2DbAccess(BenchmarkProvider provider)
        => _options = provider.ConfigureLinq2Db(new DataOptions()).UseMappingSchema(Mapping);

    public DataConnection CreateConnection() => new(_options);

    public async Task<Product?> GetProductAsync(int id)
    {
        await using var db = new DataConnection(_options);
        return await db.GetTable<Product>().FirstOrDefaultAsync(p => p.Id == id);
    }

    public async Task<List<Product>> GetProductsAsync(string category, decimal minPrice, int take)
    {
        await using var db = new DataConnection(_options);
        return await db.GetTable<Product>()
            .Where(p => p.Category == category && p.Price >= minPrice)
            .OrderBy(p => p.Id)
            .Take(take)
            .ToListAsync();
    }

    public async Task<List<ProductDto>> GetProductDtosAsync(string category, decimal minPrice, int take)
    {
        await using var db = new DataConnection(_options);
        return await db.GetTable<Product>()
            .Where(p => p.Category == category && p.Price >= minPrice)
            .OrderBy(p => p.Id)
            .Take(take)
            .Select(p => new ProductDto { Id = p.Id, Name = p.Name, Price = p.Price })
            .ToListAsync();
    }

    public async Task<List<Blog>> GetBlogsWithPostsAsync(int maxBlogId)
    {
        await using var db = new DataConnection(_options);
        return await db.GetTable<Blog>()
            .Where(b => b.Id <= maxBlogId)
            .OrderBy(b => b.Id)
            .LoadWith(b => b.Posts)
            .ToListAsync();
    }

    public async Task<int> CountProductsAsync(decimal minPrice)
    {
        await using var db = new DataConnection(_options);
        return await db.GetTable<Product>().CountAsync(p => p.IsActive && p.Price >= minPrice);
    }

    public async Task InsertAsync(InsertedProduct product)
    {
        await using var db = new DataConnection(_options);
        product.Id = await db.InsertWithInt32IdentityAsync(product);
    }

    public async Task InsertRangeAsync(List<InsertedProduct> products)
    {
        await using var db = new DataConnection(_options);
        await db.BulkCopyAsync(MultipleRows, products);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static MappingSchema CreateMapping()
    {
        var schema = new MappingSchema();
        var builder = new FluentMappingBuilder(schema);
        builder.Entity<Product>().HasTableName("Products").HasPrimaryKey(p => p.Id).HasIdentity(p => p.Id);
        builder.Entity<InsertedProduct>().HasTableName("InsertedProducts").HasPrimaryKey(p => p.Id).HasIdentity(p => p.Id);
        builder.Entity<Blog>().HasTableName("Blogs").HasPrimaryKey(b => b.Id)
            .Association(b => b.Posts, b => b.Id, p => p.BlogId);
        builder.Entity<Post>().HasTableName("Posts").HasPrimaryKey(p => p.Id);
        builder.Build();
        return schema;
    }
}
