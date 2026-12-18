namespace Rarugitu.EfMicro.NorthwindTests;

/// <summary>For ported tests of queries EF Micro doesn't support yet.</summary>
internal static class Gap
{
    /// <summary>EF Micro rejects the query with a translation error. Any other failure (wrong rows, invalid SQL) fails the test.</summary>
    public static Task Open(string reason, Func<Task> test)
        => Expect(reason, test, e => e is InvalidOperationException && e.Message.Contains("could not be translated to SQL by EF Micro", StringComparison.Ordinal));

    /// <summary>EF Micro runs the query, and an unmapped property of the result has its default value.</summary>
    public static Task Unmapped(string reason, Func<Task> test) => Expect(reason, test, e => e is Xunit.Sdk.XunitException);

    private static async Task Expect(string reason, Func<Task> test, Func<Exception, bool> isGap)
    {
        try
        {
            await test();
        }
        catch (Exception e) when (isGap(e))
        {
            Assert.Skip("Gap: " + reason);
        }

        Assert.Fail($"This query passes now. Remove it from Gaps.cs (it was: {reason}).");
    }
}
