using System.Collections;
using System.Collections.ObjectModel;
using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Infra;

/// <summary>
/// QRY-9: SQL Server's text for a list depends on its size, and is cached by it. A list that another thread changes while a
/// query is prepared must not leave a text there that does not fit later lists of that size.
/// </summary>
public sealed class InfraChangingListTests
{
    /// <summary>A list that loses its last element after each time it is read.</summary>
    private sealed class Shrinking(List<int> items) : Collection<int>(items), IEnumerable<int>
    {
        public new IEnumerator<int> GetEnumerator()
        {
            var now = items.ToArray();
            items.RemoveAt(items.Count - 1);
            return ((IEnumerable<int>)now).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void A_list_is_read_once_per_execution()
    {
        using var db = LibraryContexts.SqlServer();
        string Sql(IList<int> ids) => db.Authors.Where(a => !ids.Contains(a.Id)).Select(a => a.Id).ToQueryString();

        var changing = Sql(new Shrinking([1, 2, 3, 4]));
        var next = Sql(new List<int> { 1, 2, 3, 4 });

        Assert.Contains("NOT IN (@__ids_0_0, @__ids_0_1, @__ids_0_2, @__ids_0_3)", next, StringComparison.Ordinal);
        Assert.Equal(next, changing);
    }
}
