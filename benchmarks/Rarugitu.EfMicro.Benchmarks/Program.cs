using BenchmarkDotNet.Running;
using EfMicro.Benchmarks.Infrastructure;
using EfMicro.Benchmarks.Shared;

// Benchmark host. It starts (or connects to) the database once, creates and seeds the schema, checks that every
// library returns the same data, and then hands the remaining arguments to BenchmarkDotNet, whose child processes
// receive the connection string through the job's environment variables. See benchmarks/README.md.
//
// Own options (everything else goes to BenchmarkDotNet, e.g. --filter '*List*'):
//   --quick               ShortRun job (local checks); default is BenchmarkDotNet's default job
//   --connection <cs>     use an existing database instead of a container (or EFMICRO_BENCH_PG); its benchmark tables are dropped and recreated
//   --image <image>       container image (default postgres:15, or EFMICRO_BENCH_PG_IMAGE)
//   --provider <name>     postgresql (default; the only one implemented)
//   --verify-only         stop after the verification
var quick = false;
var verifyOnly = false;
string? connection = null;
string? image = null;
var provider = Environment.GetEnvironmentVariable(BenchmarkProvider.ProviderVariable) ?? "postgresql";
var rest = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--quick": quick = true; break;
        case "--verify-only": verifyOnly = true; break;
        case "--connection": connection = args[++i]; break;
        case "--image": image = args[++i]; break;
        case "--provider": provider = args[++i]; break;
        default: rest.Add(args[i]); break;
    }
}

var switcher = BenchmarkSwitcher.FromAssembly(typeof(BenchmarkConfig).Assembly);
if (rest.Any(a => a is "--list" or "--help" or "-h" or "--info" or "--version"))
{
    // Nothing runs, so no database is needed.
    switcher.Run([.. rest]);
    return 0;
}

if (!rest.Any(a => a is "--filter" or "-f"))
{
    rest.AddRange(["--filter", "*"]);
}

await using var server = await BenchmarkServer.StartAsync(connection, image);
Console.WriteLine($"// Database: {server.Description}");
await using (var setupProvider = BenchmarkProvider.Create(provider, server.ConnectionString))
{
    await DatabaseSetup.CreateAndSeedAsync(setupProvider);
    if (!await DatabaseSetup.VerifyAsync(setupProvider))
    {
        Console.Error.WriteLine("Verification failed: a library returned different data. Fix the benchmark before measuring.");
        return 1;
    }

    // The verification inserted rows; start the write benchmarks from an empty table.
    await using var connectionToClean = await setupProvider.OpenConnectionAsync();
    await using var truncate = connectionToClean.CreateCommand();
    truncate.CommandText = setupProvider.TruncateInsertedSql;
    await truncate.ExecuteNonQueryAsync();
}

if (verifyOnly)
{
    return 0;
}

var config = BenchmarkConfig.Create(quick, server.ConnectionString, provider);
switcher.Run([.. rest], config);
return 0;
