using Testcontainers.PostgreSql;

namespace EfMicro.Benchmarks.Shared;

/// <summary>
/// The database server for one benchmark run: an existing server (<c>--connection</c> or <c>EFMICRO_BENCH_PG</c>) or a
/// PostgreSQL container started once by the host process and removed when the run ends. Benchmark child processes never
/// start containers; they receive the connection string through <see cref="ConnectionVariable"/>.
/// </summary>
public sealed class BenchmarkServer : IAsyncDisposable
{
    /// <summary>Connection string of an existing PostgreSQL database (also how child processes find the server).</summary>
    public const string ConnectionVariable = "EFMICRO_BENCH_PG";

    /// <summary>Docker image used when no connection string is given (default <c>postgres:15</c>).</summary>
    public const string ImageVariable = "EFMICRO_BENCH_PG_IMAGE";

    private readonly PostgreSqlContainer? _container;

    private BenchmarkServer(string connectionString, PostgreSqlContainer? container, string description)
    {
        ConnectionString = connectionString;
        _container = container;
        Description = description;
    }

    public string ConnectionString { get; }

    /// <summary>Human-readable origin of the server, for the run log.</summary>
    public string Description { get; }

    public static async Task<BenchmarkServer> StartAsync(string? connectionString, string? image)
    {
        connectionString ??= Environment.GetEnvironmentVariable(ConnectionVariable);
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            return new BenchmarkServer(connectionString, null, "existing server (--connection / " + ConnectionVariable + ")");
        }

        image ??= Environment.GetEnvironmentVariable(ImageVariable) ?? "postgres:15";
        var container = new PostgreSqlBuilder(image).Build();
        await container.StartAsync();

        // Pooling is on for every library; the pool size only has to cover one benchmark at a time.
        var cs = container.GetConnectionString() + ";Maximum Pool Size=20";
        return new BenchmarkServer(cs, container, $"Testcontainers {image}");
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
