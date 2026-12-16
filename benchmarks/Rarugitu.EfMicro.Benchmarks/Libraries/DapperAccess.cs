using Dapper;
using EfMicro.Benchmarks.Infrastructure;
using EfMicro.Benchmarks.Model;

namespace EfMicro.Benchmarks.Libraries;

/// <summary>Hand-written SQL (see <see cref="DapperSql"/>) through Dapper; the baseline of every query and write scenario.</summary>
public sealed class DapperAccess(BenchmarkProvider provider) : IDataAccess
{
    private readonly DapperSql _sql = provider.Sql;
    private readonly string _insertManySql = provider.Sql.InsertMany(QueryArgs.InsertRangeCount);

    public async Task<Product?> GetProductAsync(int id)
    {
        await using var connection = await provider.OpenConnectionAsync();
        return await connection.QueryFirstOrDefaultAsync<Product>(_sql.SingleByKey, new { Id = id });
    }

    public async Task<List<Product>> GetProductsAsync(string category, decimal minPrice, int take)
    {
        await using var connection = await provider.OpenConnectionAsync();
        var rows = await connection.QueryAsync<Product>(_sql.List, new { Category = category, MinPrice = minPrice, Take = take });
        return rows.AsList();
    }

    public async Task<List<ProductDto>> GetProductDtosAsync(string category, decimal minPrice, int take)
    {
        await using var connection = await provider.OpenConnectionAsync();
        var rows = await connection.QueryAsync<ProductDto>(_sql.Projection, new { Category = category, MinPrice = minPrice, Take = take });
        return rows.AsList();
    }

    /// <summary>One JOIN query (the same shape as EF Core's single-query Include) with multi-mapping and a fix-up dictionary.</summary>
    public async Task<List<Blog>> GetBlogsWithPostsAsync(int maxBlogId)
    {
        await using var connection = await provider.OpenConnectionAsync();
        var blogs = new List<Blog>();
        var byId = new Dictionary<int, Blog>();
        await connection.QueryAsync<Blog, Post?, Blog>(
            _sql.BlogsWithPosts,
            (blog, post) =>
            {
                if (!byId.TryGetValue(blog.Id, out var existing))
                {
                    existing = blog;
                    byId.Add(blog.Id, blog);
                    blogs.Add(blog);
                }

                if (post is not null)
                {
                    existing.Posts.Add(post);
                }

                return existing;
            },
            new { MaxBlogId = maxBlogId },
            splitOn: "Id");
        return blogs;
    }

    public async Task<int> CountProductsAsync(decimal minPrice)
    {
        await using var connection = await provider.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>(_sql.Count, new { MinPrice = minPrice });
    }

    public async Task InsertAsync(InsertedProduct product)
    {
        await using var connection = await provider.OpenConnectionAsync();
        product.Id = await connection.ExecuteScalarAsync<int>(_sql.InsertOne, product);
    }

    /// <summary>One multi-row <c>INSERT ... VALUES (...), (...) RETURNING "Id"</c> (6,000 parameters for 1,000 rows).</summary>
    public async Task InsertRangeAsync(List<InsertedProduct> products)
    {
        var sql = products.Count == QueryArgs.InsertRangeCount ? _insertManySql : _sql.InsertMany(products.Count);
        var parameters = new DynamicParameters();
        for (var i = 0; i < products.Count; i++)
        {
            var p = products[i];
            parameters.Add("n" + i, p.Name);
            parameters.Add("c" + i, p.Category);
            parameters.Add("p" + i, p.Price);
            parameters.Add("s" + i, p.Stock);
            parameters.Add("a" + i, p.IsActive);
            parameters.Add("d" + i, p.CreatedAt);
        }

        await using var connection = await provider.OpenConnectionAsync();
        var i2 = 0;
        foreach (var id in await connection.QueryAsync<int>(sql, parameters))
        {
            products[i2++].Id = id;
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
