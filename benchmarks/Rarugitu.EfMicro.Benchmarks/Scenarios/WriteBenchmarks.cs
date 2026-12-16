using BenchmarkDotNet.Attributes;
using EfMicro.Benchmarks.Model;

namespace EfMicro.Benchmarks.Scenarios;

// The write scenarios insert into "InsertedProducts", which is emptied when each benchmark process starts, so the
// query data never changes. Every library reads the generated identity back, except linq2db's BulkCopy (see Linq2DbAccess).

[BenchmarkCategory("Insert: 1 row")]
public class InsertOneBenchmarks : DatabaseBenchmark
{
    private int _i;

    [GlobalSetup]
    public override void GlobalSetup()
    {
        base.GlobalSetup();
        Execute(Provider.TruncateInsertedSql);
    }

    [GlobalCleanup]
    public override void GlobalCleanup() => base.GlobalCleanup();

    [Benchmark(Baseline = true)]
    public Task Dapper() => DapperLib.InsertAsync(InsertedProduct.Create(++_i));

    [Benchmark]
    public Task EfMicro() => EfMicroLib.InsertAsync(InsertedProduct.Create(++_i));

    [Benchmark]
    public Task EfCore() => EfCoreLib.InsertAsync(InsertedProduct.Create(++_i));

    [Benchmark]
    public Task Linq2Db() => Linq2DbLib.InsertAsync(InsertedProduct.Create(++_i));
}

/// <summary>
/// 1,000 new rows per operation. The table is truncated after every iteration (16 operations, 16,000 rows) so it stays
/// small over a full run; the 1,000 entity objects are created inside the measured call for every library.
/// </summary>
[BenchmarkCategory("Insert: 1,000 rows")]
[InvocationCount(16)]
public class InsertRangeBenchmarks : DatabaseBenchmark
{
    [GlobalSetup]
    public override void GlobalSetup()
    {
        base.GlobalSetup();
        Execute(Provider.TruncateInsertedSql);
    }

    [GlobalCleanup]
    public override void GlobalCleanup() => base.GlobalCleanup();

    [IterationCleanup]
    public void IterationCleanup() => Execute(Provider.TruncateInsertedSql);

    [Benchmark(Baseline = true)]
    public Task Dapper() => DapperLib.InsertRangeAsync(CreateRows());

    [Benchmark]
    public Task EfMicro() => EfMicroLib.InsertRangeAsync(CreateRows());

    [Benchmark]
    public Task EfCore() => EfCoreLib.InsertRangeAsync(CreateRows());

    [Benchmark]
    public Task Linq2Db() => Linq2DbLib.InsertRangeAsync(CreateRows());

    private static List<InsertedProduct> CreateRows()
    {
        var rows = new List<InsertedProduct>(QueryArgs.InsertRangeCount);
        for (var i = 0; i < QueryArgs.InsertRangeCount; i++)
        {
            rows.Add(InsertedProduct.Create(i));
        }

        return rows;
    }
}
