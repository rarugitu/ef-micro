using System.Data.Common;
using BenchmarkDotNet.Attributes;
using EfMicro.Benchmarks.Infrastructure;
using EfMicro.Benchmarks.Libraries;
using LinqToDB;
using LinqToDB.Data;
using Microsoft.EntityFrameworkCore;
using Rarugitu.EfMicro;

namespace EfMicro.Benchmarks.Scenarios;

/// <summary>
/// Cost of creating and disposing the per-unit-of-work object, after the model is built (setup creates one instance of
/// each first). No database round trip. Dapper's unit of work is an (unopened) connection object, which is the baseline.
/// EF Core is measured without context pooling, the same way it is used in the other scenarios.
/// </summary>
[BenchmarkCategory("Context instance creation")]
public class ContextCreationBenchmarks
{
    private BenchmarkProvider _provider = null!;
    private MicroContextOptions _efMicroOptions = null!;
    private DbContextOptions<EfCoreBenchContext> _efCoreOptions = null!;
    private DataOptions _linq2DbOptions = null!;

    [GlobalSetup]
    public void GlobalSetup()
    {
        _provider = BenchmarkProvider.FromEnvironment();
        _efMicroOptions = EfMicroBenchContext.CreateOptions(_provider);
        _efCoreOptions = EfCoreBenchContext.CreateOptions(_provider);
        _linq2DbOptions = _provider.ConfigureLinq2Db(new DataOptions());

        // Build each model once: creation cost is measured warm, as the PRD target ("no model work") describes.
        using (var micro = new EfMicroBenchContext(_efMicroOptions))
        {
            _ = micro.Model;
        }

        using (var core = new EfCoreBenchContext(_efCoreOptions))
        {
            _ = core.Model;
        }
    }

    [GlobalCleanup]
    public void GlobalCleanup() => _provider.DisposeAsync().AsTask().GetAwaiter().GetResult();

    [Benchmark(Baseline = true)]
    public DbConnection Dapper()
    {
        var connection = _provider.CreateConnection();
        connection.Dispose();
        return connection;
    }

    [Benchmark]
    public MicroContext EfMicro()
    {
        var context = new EfMicroBenchContext(_efMicroOptions);
        context.Dispose();
        return context;
    }

    [Benchmark]
    public DbContext EfCore()
    {
        var context = new EfCoreBenchContext(_efCoreOptions);
        context.Dispose();
        return context;
    }

    [Benchmark]
    public DataConnection Linq2Db()
    {
        var connection = new DataConnection(_linq2DbOptions);
        connection.Dispose();
        return connection;
    }
}
