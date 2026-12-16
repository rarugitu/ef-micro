using System.Diagnostics;
using System.Globalization;
using EfMicro.Benchmarks.Shared;
using EfMicro.ColdStart;
using Npgsql;

// Cold start: time to the first query result in a fresh process, for a 100-entity model (PRD §9: EF Micro >= 5x faster
// than EF Core 10 without a compiled model). BenchmarkDotNet can't measure this in-process, so this harness starts one
// child process per measurement and reports medians. See benchmarks/README.md.
//
//   dotnet run -c Release --project benchmarks/Rarugitu.EfMicro.ColdStart -- [--runs 15] [--connection <cs>] [--probes efmicro,efcore]
//
// Child mode (internal): <app> child <probe>, with EFMICRO_BENCH_PG set. It prints "RESULT <in-process ms>" and one
// "PHASE <name> <ms>" line per phase.
if (args is ["child", var childProbe])
{
    Probes.Start();
    var cs = Environment.GetEnvironmentVariable(BenchmarkServer.ConnectionVariable)
             ?? throw new InvalidOperationException(BenchmarkServer.ConnectionVariable + " is not set.");
    var name = await Probes.RunAsync(childProbe, cs);
    var elapsed = Probes.Phases.Sum(p => p.Ms);
    if (name != "Row 1")
    {
        Console.Error.WriteLine($"Unexpected result: {name ?? "null"}");
        return 2;
    }

    Console.WriteLine("RESULT " + elapsed.ToString(CultureInfo.InvariantCulture));
    foreach (var (phase, ms) in Probes.Phases)
    {
        Console.WriteLine($"PHASE {phase} {ms.ToString(CultureInfo.InvariantCulture)}");
    }

    return 0;
}

var runs = 15;
string? connection = null;
var probes = Probes.Names;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--runs": runs = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--connection": connection = args[++i]; break;
        case "--probes": probes = args[++i].Split(','); break;
        default: Console.Error.WriteLine($"Unknown argument '{args[i]}'."); return 1;
    }
}

await using var server = await BenchmarkServer.StartAsync(connection, null);
Console.WriteLine($"Database: {server.Description}");
await CreateSchemaAsync(server.ConnectionString);

// Children get the connection string through the inherited environment (never on the command line).
Environment.SetEnvironmentVariable(BenchmarkServer.ConnectionVariable, server.ConnectionString);
var results = probes.ToDictionary(p => p, _ => (Wall: new List<double>(), InProcess: new List<double>(), Phases: new Dictionary<string, List<double>>()));

// One untimed round first (file cache, Docker connection), then the probes interleaved run by run so drift in the
// machine's load affects all of them alike.
foreach (var probe in probes)
{
    await RunChildAsync(probe);
}

for (var run = 1; run <= runs; run++)
{
    foreach (var probe in probes)
    {
        var (wall, inProcess, phases) = await RunChildAsync(probe);
        results[probe].Wall.Add(wall);
        results[probe].InProcess.Add(inProcess);
        foreach (var (phase, ms) in phases)
        {
            (results[probe].Phases.TryGetValue(phase, out var list) ? list : results[probe].Phases[phase] = []).Add(ms);
        }
    }

    Console.Write($"\rRun {run}/{runs}");
}

Console.WriteLine();
Console.WriteLine();
Console.WriteLine($"Cold start, 100-entity model, {runs} runs per probe (median [min-max], ms):");
Console.WriteLine();
Console.WriteLine("| Probe | Process wall time | In-process: configure + context + first query | Phases (median) |");
Console.WriteLine("|---|---:|---:|---|");
foreach (var probe in probes)
{
    var (wall, inProcess, phases) = results[probe];
    var phaseText = string.Join(", ", phases.Select(p => FormattableString.Invariant($"{p.Key} {Median(p.Value):0.0}")));
    Console.WriteLine($"| {probe} | {Format(wall)} | {Format(inProcess)} | {phaseText} |");
}

if (results.TryGetValue("efmicro", out var micro) && results.TryGetValue("efcore", out var core))
{
    Console.WriteLine();
    Console.WriteLine(FormattableString.Invariant(
        $"EF Core / EF Micro: {Median(core.InProcess) / Median(micro.InProcess):0.00}x in-process, {Median(core.Wall) / Median(micro.Wall):0.00}x process wall time (PRD target: >= 5x)."));
}

return 0;

static async Task<(double Wall, double InProcess, List<(string Phase, double Ms)> Phases)> RunChildAsync(string probe)
{
    var self = typeof(Probes).Assembly.Location;
    var host = Environment.ProcessPath!;
    var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    if (Path.GetFileNameWithoutExtension(host) == "dotnet")
    {
        start.ArgumentList.Add(self);
    }

    start.ArgumentList.Add("child");
    start.ArgumentList.Add(probe);
    var stopwatch = Stopwatch.StartNew();
    using var process = Process.Start(start)!;
    var output = await process.StandardOutput.ReadToEndAsync();
    var error = await process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    var wall = stopwatch.Elapsed.TotalMilliseconds;
    var line = output.Split('\n').FirstOrDefault(l => l.StartsWith("RESULT ", StringComparison.Ordinal));
    if (process.ExitCode != 0 || line is null)
    {
        throw new InvalidOperationException($"Probe '{probe}' failed (exit code {process.ExitCode}):\n{output}\n{error}");
    }

    var phases = output.Split('\n')
        .Where(l => l.StartsWith("PHASE ", StringComparison.Ordinal))
        .Select(l => l.Trim().Split(' '))
        .Select(p => (p[1], double.Parse(p[2], CultureInfo.InvariantCulture)))
        .ToList();
    return (wall, double.Parse(line["RESULT ".Length..], CultureInfo.InvariantCulture), phases);
}

static double Median(List<double> values)
{
    var sorted = values.Order().ToArray();
    return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
}

static string Format(List<double> values)
    => FormattableString.Invariant($"{Median(values):0.0} [{values.Min():0.0}-{values.Max():0.0}]");

static async Task CreateSchemaAsync(string connectionString)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    for (var i = 1; i <= 100; i++)
    {
        var table = $"Entity{i:000}";
        var previous = i > 1 ? $", \"PreviousId\" integer NULL REFERENCES \"Entity{i - 1:000}\" (\"Id\")" : "";
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            DROP TABLE IF EXISTS "{table}" CASCADE;
            CREATE TABLE "{table}" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "Name" text NOT NULL,
                "Code" text NULL,
                "Amount" numeric(18,2) NOT NULL,
                "Quantity" integer NOT NULL,
                "IsEnabled" boolean NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL{previous}
            );
            INSERT INTO "{table}" ("Id", "Name", "Code", "Amount", "Quantity", "IsEnabled", "CreatedAt")
            VALUES (1, 'Row 1', 'C1', 1.5, 1, TRUE, TIMESTAMPTZ '2026-01-01 00:00:00+00');
            """;
        await command.ExecuteNonQueryAsync();
    }
}
