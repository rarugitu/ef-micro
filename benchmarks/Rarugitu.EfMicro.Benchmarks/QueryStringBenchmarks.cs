using BenchmarkDotNet.Attributes;
using Rarugitu.EfMicro;

namespace Rarugitu.EfMicro.Benchmarks;

/// <summary>Measures parameter extraction plus a plan-cache hit (QRY-10), without a database.</summary>
[MemoryDiagnoser]
[BenchmarkCategory("EF Micro: plan cache hit, no database")]
public class QueryStringBenchmarks
{
    private BenchContext _context = null!;

    [GlobalSetup]
    public void Setup()
    {
        _context = new BenchContext();
        _ = _context.Model;
    }

    [GlobalCleanup]
    public void Cleanup() => _context.Dispose();

    [Benchmark]
    public string CachedQueryToString()
    {
        var id = 42;
        return _context.Items.Where(i => i.Id > id).OrderBy(i => i.Name).Take(10).ToQueryString();
    }

    public sealed class BenchContext : MicroContext
    {
        public MicroSet<Item> Items { get; init; } = null!;

        protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseNpgsql("Host=localhost");
    }

    public sealed class Item
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";
    }
}
