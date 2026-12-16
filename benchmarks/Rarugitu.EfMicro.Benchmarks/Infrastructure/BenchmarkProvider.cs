using System.Data.Common;
using LinqToDB;
using Microsoft.EntityFrameworkCore;
using Rarugitu.EfMicro;

namespace EfMicro.Benchmarks.Infrastructure;

/// <summary>
/// Everything that differs per database: how each library connects, the schema and seed script, and the hand-written
/// SQL used by Dapper. PostgreSQL is the only implementation today; a SQL Server variant is a second subclass
/// (T-SQL schema/seed, <c>TOP</c>/<c>OUTPUT INSERTED</c> in <see cref="DapperSql"/>, <c>UseSqlServer</c> for each ORM)
/// plus a case in <see cref="Create"/>. Benchmarks never reference a provider directly.
/// </summary>
public abstract class BenchmarkProvider : IAsyncDisposable
{
    /// <summary>Selects the provider in child processes (default <c>postgresql</c>).</summary>
    public const string ProviderVariable = "EFMICRO_BENCH_PROVIDER";

    protected BenchmarkProvider(string connectionString) => ConnectionString = connectionString;

    public abstract string Name { get; }

    public string ConnectionString { get; }

    /// <summary>The hand-written statements Dapper runs; same shape as what the ORMs generate.</summary>
    public abstract DapperSql Sql { get; }

    /// <summary>Drops and recreates the benchmark tables (one script; statements separated by <c>;</c>).</summary>
    public abstract string SchemaSql { get; }

    /// <summary>Seeds <see cref="Model.QueryArgs.ProductCount"/> products, the blogs and their posts.</summary>
    public abstract string SeedSql { get; }

    /// <summary>Empties the insert target table between write benchmarks.</summary>
    public abstract string TruncateInsertedSql { get; }

    public abstract DbConnection CreateConnection();

    public abstract ValueTask<DbConnection> OpenConnectionAsync();

    public abstract MicroContextOptionsBuilder ConfigureEfMicro(MicroContextOptionsBuilder builder);

    public abstract DbContextOptionsBuilder ConfigureEfCore(DbContextOptionsBuilder builder);

    public abstract DataOptions ConfigureLinq2Db(DataOptions options);

    public abstract ValueTask DisposeAsync();

    public static BenchmarkProvider Create(string? name, string connectionString)
        => (name ?? "postgresql").ToLowerInvariant() switch
        {
            "postgresql" or "postgres" or "pg" => new PostgreSqlBenchmarkProvider(connectionString),
            _ => throw new NotSupportedException(
                $"Benchmark provider '{name}' is not implemented. Only 'postgresql' exists; SQL Server needs a BenchmarkProvider subclass."),
        };

    /// <summary>The provider for a benchmark child process, from the variables the host sets on the job.</summary>
    public static BenchmarkProvider FromEnvironment()
    {
        var cs = Environment.GetEnvironmentVariable(Shared.BenchmarkServer.ConnectionVariable)
                 ?? throw new InvalidOperationException(
                     $"{Shared.BenchmarkServer.ConnectionVariable} is not set. Start the benchmarks through Program (it starts the database and sets it).");
        return Create(Environment.GetEnvironmentVariable(ProviderVariable), cs);
    }
}

/// <summary>SQL text for the Dapper benchmarks. Parameters are named after the properties of the argument objects.</summary>
public sealed record DapperSql(
    string SingleByKey,
    string List,
    string Projection,
    string BlogsWithPosts,
    string Count,
    string InsertOne,
    Func<int, string> InsertMany);
