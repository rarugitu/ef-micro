namespace Rarugitu.EfMicro.NorthwindTests;

/// <summary>For ported tests of queries EF Micro doesn't support yet.</summary>
internal static class Gap
{
    /// <summary>EF Micro rejects the query with a translation error. Any other failure (wrong rows, invalid SQL) fails the test.</summary>
    public static async Task Open(string reason, Func<Task> test)
    {
        try
        {
            await test();
        }
        catch (InvalidOperationException e) when (e.Message.Contains("could not be translated to SQL by EF Micro", StringComparison.Ordinal))
        {
            Assert.Skip("Gap: " + reason);
        }

        Assert.Fail($"This query passes now. Remove it from Gaps.cs (it was: {reason}).");
    }

    /// <summary>
    /// EF Micro runs the query, but its results differ from EF Core's. <paramref name="actual"/> runs it and asserts the exact
    /// results of EF Micro, so any other results fail the test.
    /// </summary>
    public static async Task Differs(string reason, Func<Task> actual)
    {
        await actual();
        Assert.Skip("Gap: " + reason);
    }
}
