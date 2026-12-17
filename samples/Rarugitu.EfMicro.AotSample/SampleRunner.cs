using System.Diagnostics;

namespace Rarugitu.EfMicro.AotSample;

/// <summary>One feature area exercised by the sample.</summary>
internal interface ISampleSection
{
    string Name { get; }

    /// <summary>Whether the section needs a live database.</summary>
    bool NeedsDatabase { get; }

    Task RunAsync(SampleRunner runner);
}

/// <summary>Runs sections, collects failed checks and turns them into the exit code.</summary>
internal sealed class SampleRunner(string? connectionString)
{
    private readonly List<string> _failures = [];
    private readonly List<string> _knownIssues = [];
    private string _section = "";
    private bool _inKnownIssue;

    /// <summary>
    /// True when running as a NativeAOT binary: nothing is JIT-compiled. (RuntimeFeature.IsDynamicCodeSupported is not
    /// usable: PublishAot turns it off for `dotnet run` too.)
    /// </summary>
    public static bool IsNativeAot { get; } = System.Runtime.JitInfo.GetCompiledMethodCount() == 0;

    public bool HasDatabase => connectionString is not null;

    public SampleContext CreateContext() => new(connectionString ?? SampleDatabase.OfflineConnectionString);

    /// <summary>Creates a context from options built by hand (the constructor DI uses), on the sample database.</summary>
    public SampleContext CreateContext(Action<MicroContextOptionsBuilder<SampleContext>> configure)
    {
        var builder = new MicroContextOptionsBuilder<SampleContext>();
        SampleDatabase.Use(builder, ConnectionString);
        configure(builder);
        return new SampleContext(builder.Options);
    }

    public string ConnectionString => connectionString ?? throw new InvalidOperationException($"{SampleDatabase.ConnectionVariable} is not set.");

    public void Check(bool condition, string what)
    {
        if (!condition)
        {
            _failures.Add($"{_section}: {what}");
            Console.Error.WriteLine(_inKnownIssue ? $"  (known issue) {what}" : $"  FAILED: {what}");
        }
    }

    public void Equal<T>(T expected, T actual, string what)
        => Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{what} (expected '{expected}', got '{actual}')");

    public void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual, string what)
    {
        var e = expected.ToList();
        var a = actual.ToList();
        Check(e.SequenceEqual(a), $"{what} (expected [{string.Join(", ", e)}], got [{string.Join(", ", a)}])");
    }

    /// <summary>
    /// Runs checks that hit a known EF Micro library bug under NativeAOT (listed in <see cref="KnownLibraryIssues"/>). Under
    /// JIT they must pass like any other check. Under NativeAOT a failure is reported as [known] instead of failing the run,
    /// so the rest of the sample still runs; when the bug is fixed the run prints [fixed] and the wrapper should be removed.
    /// </summary>
    public async Task KnownLibraryIssueAsync(string issue, Func<Task> checks)
    {
        if (!IsNativeAot)
        {
            await checks();
            return;
        }

        var before = _failures.Count;
        string? failure = null;
        _inKnownIssue = true;
        try
        {
            await checks();
        }
        catch (Exception e)
        {
            failure = $"threw {e.GetType().Name}: {e.Message}";
        }
        finally
        {
            _inKnownIssue = false;
        }

        if (_failures.Count > before)
        {
            failure ??= string.Join("; ", _failures.Skip(before));
            _failures.RemoveRange(before, _failures.Count - before);
        }

        var line = failure is null
            ? $"{_section}: {issue} no longer reproduces under NativeAOT: remove the KnownLibraryIssueAsync wrapper"
            : $"{_section}: {issue}: {failure}";
        _knownIssues.Add((failure is null ? "[fixed] " : "[known] ") + line);
        Console.WriteLine((failure is null ? "  [fixed] " : "  [known] ") + issue);
    }

    /// <summary>Checks that <paramref name="action"/> throws <typeparamref name="TException"/> (or a subclass) and returns it.</summary>
    public async Task<TException?> ThrowsAsync<TException>(Func<Task> action, string what)
        where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException e)
        {
            return e;
        }
        catch (Exception e)
        {
            Check(false, $"{what} (expected {typeof(TException).Name}, got {e.GetType().Name}: {e.Message})");
            return null;
        }

        Check(false, $"{what} (expected {typeof(TException).Name}, nothing was thrown)");
        return null;
    }

    public async Task<int> RunAsync(IReadOnlyList<ISampleSection> sections, IReadOnlyList<string> pending)
    {
        Console.WriteLine($"EF Micro AOT sample, running {(IsNativeAot ? "as a NativeAOT binary" : "under the JIT")} on {SampleDatabase.Provider}");
        foreach (var section in sections)
        {
            _section = section.Name;
            if (section.NeedsDatabase && !HasDatabase)
            {
                Console.WriteLine($"[skip] {section.Name} ({SampleDatabase.ConnectionVariable} not set)");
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

        foreach (var issue in _knownIssues)
        {
            Console.WriteLine(issue);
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

/// <summary>
/// Justifications for the only trim/AOT suppressions in the sample. They are about expression trees that the C# compiler
/// builds in user code, not about EF Micro (which publishes without warnings).
/// </summary>
internal static class AotJustification
{
    /// <summary>
    /// For an anonymous type (<c>new { o.Id }</c>) the compiler calls <c>Expression.New(ConstructorInfo, IEnumerable&lt;Expression&gt;, MemberInfo[])</c>;
    /// for a member initializer (<c>new Dto { Id = o.Id }</c>) it calls <c>Expression.Bind(MethodInfo, Expression)</c>. Both are
    /// [RequiresUnreferencedCode] because they map accessor methods back to properties by reflection. The accessors are
    /// referenced directly (ldtoken) by the compiled tree, and the sample's AOT run checks every such projection.
    /// </summary>
    public const string ProjectionTrees = "Compiler-built LINQ projection trees (anonymous types, member init) reference their accessors directly; the AOT run verifies them.";

    /// <summary>
    /// An array literal inside a query (<c>new[] { "a", "b" }.Contains(x)</c>) becomes <c>Expression.NewArrayInit</c>, which is
    /// [RequiresDynamicCode]. EF Micro evaluates it once into a parameter; the element type is a reference type, so no
    /// value-type array instantiation is needed at run time.
    /// </summary>
    public const string ArrayLiteralTrees = "Compiler-built array literal in a LINQ query (reference-type elements); the AOT run verifies it.";
}
