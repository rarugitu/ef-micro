namespace Rarugitu.EfMicro.NorthwindTests;

/// <summary>For the overrides of ported tests whose query EF Micro rejects on purpose.</summary>
internal static class Rejected
{
    /// <summary>
    /// The query throws, and the message says why.
    /// </summary>
    public static Task With(string reason, Func<Task> query) => With<InvalidOperationException>(reason, query);

    public static async Task With<TException>(string reason, Func<Task> query)
        where TException : Exception
    {
        var exception = await Assert.ThrowsAsync<TException>(query);
        Assert.Contains(reason, exception.Message);
    }
}
