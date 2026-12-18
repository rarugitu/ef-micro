using System.Collections;

namespace Rarugitu.EfMicro.NorthwindTests.TestUtilities;

/// <summary>The parts of EF Core's TestHelpers (MIT) the ported asserters use.</summary>
public static class TestHelpers
{
    public static int AssertResults<T>(
        IList<T> expected, IList<T> actual, Func<T, object?>? elementSorter, Action<T, T>? elementAsserter, bool verifyOrdered)
    {
        Assert.Equal(expected.Count, actual.Count);

        if (elementSorter == null
            && !verifyOrdered
            && expected.Count > 1
            && expected.FirstOrDefault(e => e != null) is T nonNullElement
            && nonNullElement.GetType().GetInterface(nameof(IComparable)) == null)
        {
            if (elementAsserter != null)
            {
                throw new InvalidOperationException("The results are not ordered: add an element sorter or set assertOrder.");
            }

            foreach (var item in expected)
            {
                Assert.True(actual.Contains(item), $"Expected item '{Render(item)}' not found in: '{string.Join(", ", actual.Take(10).Select(Render))}'...");
            }

            return actual.Count;
        }

        elementSorter ??= e => e;
        elementAsserter ??= Assert.Equal;
        if (!verifyOrdered)
        {
            expected = expected.OrderBy(elementSorter).ToList();
            actual = actual.OrderBy(elementSorter).ToList();
        }

        for (var i = 0; i < expected.Count; i++)
        {
            elementAsserter(expected[i], actual[i]);
        }

        return actual.Count;
    }

    /// <summary>Runs the operation in a transaction that is rolled back.</summary>
    public static async Task ExecuteWithStrategyInTransactionAsync(
        Func<MicroContext> createContext, Action<DatabaseFacade, IDbContextTransaction> useTransaction, Func<MicroContext, Task> operation)
    {
        await using var context = createContext();
        await using var transaction = await context.BeginTransactionAsync();
        await operation(context);
    }

    private static object? Render<T>(T element)
        => element is not string and IList list ? $"[{string.Join(", ", list.Cast<object?>().Take(4))}{(list.Count > 4 ? "..." : "")}]" : element;
}

/// <summary>EF Micro never tracks, so tracking modes change nothing.</summary>
internal sealed class TrackingRewriter(QueryTrackingBehavior behavior) : ExpressionVisitor
{
    public QueryTrackingBehavior Behavior { get; } = behavior;
}

internal sealed class ProcedurallyGeneratedQueryExecutor
{
    public void Execute<T>(IQueryable<T> query, MicroContext context, string testMethodName) => throw new NotSupportedException();
}
