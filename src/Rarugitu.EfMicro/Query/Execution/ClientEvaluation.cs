using System.Runtime.CompilerServices;

namespace Rarugitu.EfMicro.Query.Execution;

/// <summary>
/// The code in a plan's final projection that has no SQL translation, so it runs on the client for the rows the query
/// returns (QRY-8). Contexts with different options share plans, so each execution checks whether it may run.
/// </summary>
/// <param name="code">The code, as the warning shows it: without the values of constants (DIA-1).</param>
/// <param name="error">The message of the error when it may not run, without values too.</param>
/// <param name="errorWithValues">The same message for contexts with sensitive data logging.</param>
/// <param name="allowedByQuery">Whether the query calls <c>AllowClientEvaluation()</c>.</param>
internal sealed class ClientEvaluation(string code, string error, string errorWithValues, bool allowedByQuery)
{
    // Per logger: the number of rows in its last warning.
    private readonly ConditionalWeakTable<object, StrongBox<int>> _reported = new();

    public string Code { get; } = code;

    /// <summary>Throws, before anything is sent to the database, unless the query or the context's options allow client code.</summary>
    public void EnsureAllowed(MicroContextOptions options)
    {
        if (!allowedByQuery && !options.IsClientEvaluationAllowed)
        {
            throw new InvalidOperationException(options.IsSensitiveDataLoggingEnabled ? errorWithValues : error);
        }
    }

    /// <summary>
    /// Whether <paramref name="logger"/> should warn about an execution that returned <paramref name="rows"/> rows: the
    /// first time client code ran, and again each time the rows grew tenfold since its last warning. So a query that runs
    /// often does not flood the log, and one whose result became large is still reported.
    /// </summary>
    public bool ShouldWarn(object logger, int rows)
    {
        if (rows == 0)
        {
            return false;
        }

        var reported = _reported.GetValue(logger, static _ => new StrongBox<int>());
        var last = Volatile.Read(ref reported.Value);
        return rows >= last * 10L && Interlocked.CompareExchange(ref reported.Value, rows, last) == last;
    }
}
