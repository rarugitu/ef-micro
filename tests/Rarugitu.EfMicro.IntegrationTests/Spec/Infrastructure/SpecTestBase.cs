using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;

/// <summary>Common helpers for the black-box spec suites (one abstract suite per PRD area, one subclass per provider).</summary>
public abstract class SpecTestBase(SpecFixture fixture)
{
    protected SpecFixture Fixture { get; } = fixture;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A unique marker for rows a test writes, so tests never see each other's data.</summary>
    protected static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>Asserts sequence equality (a helper so collection expressions bind to arrays, not spans, in async tests).</summary>
    protected static void AssertSeq<T>(T[] expected, IEnumerable<T> actual) => Assert.Equal(expected, actual);

    /// <summary>Sorted ids, for order-independent set comparisons.</summary>
    protected static int[] Sorted(IEnumerable<int> ids) => [.. ids.Order()];

    /// <summary>Creates a logger factory that records every message (DIA-1).</summary>
    protected static (ILoggerFactory Factory, CapturingLoggerProvider Logs) CaptureLogs()
    {
        var logs = new CapturingLoggerProvider();
        var factory = LoggerFactory.Create(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        return (factory, logs);
    }

    /// <summary>Distinct SQL statements found in captured log messages (the text from the first SELECT/INSERT/UPDATE/DELETE on).</summary>
    protected static string[] LoggedStatements(CapturingLoggerProvider logs, string keyword = "SELECT")
        => [.. logs.Messages
            .Select(m => m.Message)
            .Where(m => m.Contains(keyword, StringComparison.Ordinal))
            .Select(m => m[m.IndexOf(keyword, StringComparison.Ordinal)..].Trim())
            .Distinct()];

    /// <summary>
    /// Asserts that <paramref name="action"/> throws something other than <see cref="NotImplementedException"/>, for
    /// requirements that say "throws" without fixing the exception type.
    /// </summary>
    protected static async Task<Exception> ThrowsSpecAsync(Func<Task> action)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(action);
        Assert.False(error is NotImplementedException, $"Expected a behavioral exception, got NotImplementedException: {error.Message}");
        return error;
    }

    /// <summary>The SQL of <c>ToQueryString()</c> without parameter declarations and comments (lines starting with --, DECLARE or SET).</summary>
    protected static string SqlBody(string queryString)
        => string.Join('\n', queryString.Split('\n').Where(line =>
        {
            var trimmed = line.TrimStart();
            return !trimmed.StartsWith("--", StringComparison.Ordinal)
                   && !trimmed.StartsWith("DECLARE", StringComparison.OrdinalIgnoreCase)
                   && !trimmed.StartsWith("SET ", StringComparison.OrdinalIgnoreCase);
        }));
}
