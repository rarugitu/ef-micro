using EfMicro.Benchmarks.Model;

namespace EfMicro.Benchmarks.Libraries;

/// <summary>
/// One implementation per library, each in its own file so that every file imports exactly one library's LINQ
/// extension methods (EF Micro, EF Core and linq2db all define <c>ToListAsync</c>, <c>CountAsync</c>, ... on
/// <see cref="IQueryable{T}"/>). The namespace deliberately is not under <c>Rarugitu.EfMicro</c>: an enclosing
/// namespace would put EF Micro's extensions in scope ahead of a file's <c>using</c> directives.
/// </summary>
/// <remarks>
/// Every operation is one unit of work that rents a pooled connection and returns it: Dapper and linq2db open/dispose
/// their connection per call, and EF Micro and EF Core do the same internally (their context instances are reused, as
/// neither holds a connection between operations).
/// </remarks>
public interface IDataAccess : IAsyncDisposable
{
    Task<Product?> GetProductAsync(int id);

    Task<List<Product>> GetProductsAsync(string category, decimal minPrice, int take);

    Task<List<ProductDto>> GetProductDtosAsync(string category, decimal minPrice, int take);

    Task<List<Blog>> GetBlogsWithPostsAsync(int maxBlogId);

    Task<int> CountProductsAsync(decimal minPrice);

    Task InsertAsync(InsertedProduct product);

    Task InsertRangeAsync(List<InsertedProduct> products);
}
