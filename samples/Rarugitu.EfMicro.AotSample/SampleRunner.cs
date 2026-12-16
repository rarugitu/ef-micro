using System.Diagnostics;

namespace Rarugitu.EfMicro.AotSample;

/// <summary>One feature area exercised by the sample.</summary>
internal interface ISampleSection
{
    string Name { get; }

    /// <summary>Whether the section needs a live PostgreSQL database.</summary>
    bool NeedsDatabase { get; }

    Task RunAsync(SampleRunner runner);
}

/// <summary>Runs sections, collects failed checks and turns them into the exit code.</summary>
internal sealed class SampleRunner(string? connectionString)
{
    private readonly List<string> _failures = [];
    private string _section = "";

    public bool HasDatabase => connectionString is not null;

    public SampleContext CreateContext() => new(connectionString ?? "Host=localhost;Database=efmicro_sample");

    public string ConnectionString => connectionString ?? throw new InvalidOperationException("EFMICRO_PG_CONNECTION is not set.");

    public void Check(bool condition, string what)
    {
        if (!condition)
        {
            _failures.Add($"{_section}: {what}");
            Console.Error.WriteLine($"  FAILED: {what}");
        }
    }

    public void Equal<T>(T expected, T actual, string what)
        => Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{what} (expected '{expected}', got '{actual}')");

    public async Task<int> RunAsync(IReadOnlyList<ISampleSection> sections, IReadOnlyList<string> pending)
    {
        foreach (var section in sections)
        {
            _section = section.Name;
            if (section.NeedsDatabase && !HasDatabase)
            {
                Console.WriteLine($"[skip] {section.Name} (EFMICRO_PG_CONNECTION not set)");
                continue;
            }

            var before = _failures.Count;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                await section.RunAsync(this);
            }
            catch (Exception e)
            {
                _failures.Add($"{section.Name}: threw {e.GetType().Name}: {e.Message}");
                Console.Error.WriteLine($"  FAILED: {e}");
            }

            Console.WriteLine($"[{(_failures.Count == before ? "pass" : "FAIL")}] {section.Name} ({stopwatch.ElapsedMilliseconds} ms)");
        }

        foreach (var name in pending)
        {
            Console.WriteLine($"[todo] {name}");
        }

        if (_failures.Count > 0)
        {
            Console.Error.WriteLine($"AOT sample FAILED ({_failures.Count}):");
            foreach (var failure in _failures)
            {
                Console.Error.WriteLine("- " + failure);
            }

            return 1;
        }

        Console.WriteLine("AOT sample passed.");
        return 0;
    }
}
