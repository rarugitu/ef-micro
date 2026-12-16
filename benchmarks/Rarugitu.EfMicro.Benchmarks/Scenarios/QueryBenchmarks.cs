using BenchmarkDotNet.Attributes;
using EfMicro.Benchmarks.Model;

namespace EfMicro.Benchmarks.Scenarios;

// The read scenarios. Every library runs the same query shape against the same rows; Dapper is the baseline.
// The ORMs use their dynamic LINQ path with a warm query/plan cache (no compiled or precompiled queries).

[BenchmarkCategory("Query: single row by key")]
public class SingleByKeyBenchmarks : DatabaseBenchmark
{
    private int _id;

    [GlobalSetup]
    public override void GlobalSetup() => base.GlobalSetup();

    [GlobalCleanup]
    public override void GlobalCleanup() => base.GlobalCleanup();

    // Cycles through every seeded id, identically for each library.
    private int NextId() => _id = _id % QueryArgs.ProductCount + 1;

    [Benchmark(Baseline = true)]
    public Task<Product?> Dapper() => DapperLib.GetProductAsync(NextId());

    [Benchmark]
    public Task<Product?> EfMicro() => EfMicroLib.GetProductAsync(NextId());

    [Benchmark]
    public Task<Product?> EfCore() => EfCoreLib.GetProductAsync(NextId());

    [Benchmark]
    public Task<Product?> Linq2Db() => Linq2DbLib.GetProductAsync(NextId());
}

[BenchmarkCategory("Query: 100-row list (filter + order)")]
public class ListBenchmarks : DatabaseBenchmark
{
    [GlobalSetup]
    public override void GlobalSetup() => base.GlobalSetup();

    [GlobalCleanup]
    public override void GlobalCleanup() => base.GlobalCleanup();

    [Benchmark(Baseline = true)]
    public Task<List<Product>> Dapper() => DapperLib.GetProductsAsync(QueryArgs.Category, QueryArgs.MinPrice, QueryArgs.Take);

    [Benchmark]
    public Task<List<Product>> EfMicro() => EfMicroLib.GetProductsAsync(QueryArgs.Category, QueryArgs.MinPrice, QueryArgs.Take);

    [Benchmark]
    public Task<List<Product>> EfCore() => EfCoreLib.GetProductsAsync(QueryArgs.Category, QueryArgs.MinPrice, QueryArgs.Take);

    [Benchmark]
    public Task<List<Product>> Linq2Db() => Linq2DbLib.GetProductsAsync(QueryArgs.Category, QueryArgs.MinPrice, QueryArgs.Take);
}

[BenchmarkCategory("Query: projection to DTO (100 rows)")]
public class ProjectionBenchmarks : DatabaseBenchmark
{
    [GlobalSetup]
    public override void GlobalSetup() => base.GlobalSetup();

    [GlobalCleanup]
    public override void GlobalCleanup() => base.GlobalCleanup();

    [Benchmark(Baseline = true)]
    public Task<List<ProductDto>> Dapper() => DapperLib.GetProductDtosAsync(QueryArgs.Category, QueryArgs.MinPrice, QueryArgs.Take);

    [Benchmark]
    public Task<List<ProductDto>> EfMicro() => EfMicroLib.GetProductDtosAsync(QueryArgs.Category, QueryArgs.MinPrice, QueryArgs.Take);

    [Benchmark]
    public Task<List<ProductDto>> EfCore() => EfCoreLib.GetProductDtosAsync(QueryArgs.Category, QueryArgs.MinPrice, QueryArgs.Take);

    [Benchmark]
    public Task<List<ProductDto>> Linq2Db() => Linq2DbLib.GetProductDtosAsync(QueryArgs.Category, QueryArgs.MinPrice, QueryArgs.Take);
}

[BenchmarkCategory("Query: Include collection (20 x 5)")]
public class IncludeBenchmarks : DatabaseBenchmark
{
    [GlobalSetup]
    public override void GlobalSetup() => base.GlobalSetup();

    [GlobalCleanup]
    public override void GlobalCleanup() => base.GlobalCleanup();

    [Benchmark(Baseline = true)]
    public Task<List<Blog>> Dapper() => DapperLib.GetBlogsWithPostsAsync(QueryArgs.MaxBlogId);

    [Benchmark]
    public Task<List<Blog>> EfMicro() => EfMicroLib.GetBlogsWithPostsAsync(QueryArgs.MaxBlogId);

    [Benchmark]
    public Task<List<Blog>> EfCore() => EfCoreLib.GetBlogsWithPostsAsync(QueryArgs.MaxBlogId);

    [Benchmark]
    public Task<List<Blog>> Linq2Db() => Linq2DbLib.GetBlogsWithPostsAsync(QueryArgs.MaxBlogId);
}

[BenchmarkCategory("Query: Count with filter")]
public class CountBenchmarks : DatabaseBenchmark
{
    [GlobalSetup]
    public override void GlobalSetup() => base.GlobalSetup();

    [GlobalCleanup]
    public override void GlobalCleanup() => base.GlobalCleanup();

    [Benchmark(Baseline = true)]
    public Task<int> Dapper() => DapperLib.CountProductsAsync(QueryArgs.MinPrice);

    [Benchmark]
    public Task<int> EfMicro() => EfMicroLib.CountProductsAsync(QueryArgs.MinPrice);

    [Benchmark]
    public Task<int> EfCore() => EfCoreLib.CountProductsAsync(QueryArgs.MinPrice);

    [Benchmark]
    public Task<int> Linq2Db() => Linq2DbLib.CountProductsAsync(QueryArgs.MinPrice);
}
