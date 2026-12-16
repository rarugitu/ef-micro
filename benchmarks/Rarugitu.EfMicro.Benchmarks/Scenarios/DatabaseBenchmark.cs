using EfMicro.Benchmarks.Infrastructure;
using EfMicro.Benchmarks.Libraries;

namespace EfMicro.Benchmarks.Scenarios;

/// <summary>
/// Base of the database scenarios. Each benchmark method runs in its own process (BenchmarkDotNet's default), and only
/// the library it measures is created, on first use (the warm-up absorbs that), so no other ORM is loaded alongside it.
/// </summary>
public abstract class DatabaseBenchmark
{
    private IDataAccess? _dapper;
    private IDataAccess? _efMicro;
    private IDataAccess? _efCore;
    private IDataAccess? _linq2Db;

    protected BenchmarkProvider Provider { get; private set; } = null!;

    protected IDataAccess DapperLib => _dapper ??= new DapperAccess(Provider);

    protected IDataAccess EfMicroLib => _efMicro ??= new EfMicroAccess(Provider);

    protected IDataAccess EfCoreLib => _efCore ??= new EfCoreAccess(Provider);

    protected IDataAccess Linq2DbLib => _linq2Db ??= new Linq2DbAccess(Provider);

    public virtual void GlobalSetup() => Provider = BenchmarkProvider.FromEnvironment();

    public virtual void GlobalCleanup()
    {
        foreach (var lib in new[] { _dapper, _efMicro, _efCore, _linq2Db })
        {
            lib?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        Provider.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    protected void Execute(string sql)
    {
        using var connection = Provider.CreateConnection();
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
