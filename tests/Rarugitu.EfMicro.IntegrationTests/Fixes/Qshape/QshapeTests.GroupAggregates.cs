namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// Aggregates and keys of a group: Distinct before a selector, and groups read inside a subquery.
public abstract partial class QshapeTests
{
    private const string ComputedAfterDistinct = "a value computed after Distinct()";

    [Fact]
    public async Task Distinct_on_the_rows_of_a_group_changes_nothing()
        => await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.G).Select(g => new
        {
            g.Key,
            Sum = g.Distinct().Sum(i => i.Id % 2),
            Average = g.Distinct().Average(i => i.C),
            Count = g.Distinct().Count(),
            Selected = g.Where(i => i.Id > 1).Distinct().Select(i => i.M).Sum(),
        }));

    [Fact]
    public async Task Distinct_values_of_a_group_are_aggregated_once()
        => await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => 1).Select(g => new
        {
            Sum = g.Select(i => i.H).Distinct().Sum(),
            Identity = g.Select(i => i.H).Distinct().Sum(h => h),
            Count = g.Select(i => i.H).Distinct().Count(h => h > 1),
            Max = g.Select(i => i.H).Distinct().Max(h => h % 5),
            Again = g.Select(i => i.H).Distinct().Select(h => h % 2).Distinct().Sum(),
        }));

    [Fact]
    public async Task Selector_after_Distinct_values_of_a_group_is_a_translation_error()
    {
        await AssertUntranslatableAsync(r => r.Items.GroupBy(i => 1).Select(g => g.Select(i => i.H).Distinct().Sum(h => h % 2)), ComputedAfterDistinct);
        await AssertUntranslatableAsync(r => r.Items.GroupBy(i => 1).Select(g => g.Select(i => i.H).Distinct().Select(h => h % 2).Average()), ComputedAfterDistinct);
        await AssertUntranslatableAsync(r => r.Items.GroupBy(i => 1).Select(g => g.Select(i => i.H).Distinct().Select(h => h % 2).Count()), ComputedAfterDistinct);

        // The related entity repeats, so its Distinct can't be ignored.
        await AssertUntranslatableAsync(r => r.Parts.GroupBy(p => 1).Select(g => g.Select(p => p.Item).Distinct().Sum(i => i.H)), ComputedAfterDistinct);
        await AssertUntranslatableAsync(r => r.Parts.GroupBy(p => 1, p => p.Item).Select(g => g.Distinct().Sum(i => i.H)), ComputedAfterDistinct);
    }

    [Fact]
    public async Task Count_of_a_group_inside_a_subquery_counts_the_group()
    {
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.G).Select(g => new { g.Key, C = g.Count() })
            .Select(x => new { x.Key, V = r.Parts.Where(p => p.ItemId == x.Key).Select(p => x.C).FirstOrDefault() }));
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.G).Select(g => new { g.Key, C = g.LongCount() })
            .OrderBy(x => r.Parts.Count(p => p.Q == x.C)).ThenBy(x => x.Key).Select(x => new { x.Key, N = r.Parts.Count(p => p.Q == x.C) }));
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.G).Select(g => new { g.Key, V = r.Parts.Count(p => p.Q == g.Count()) }));
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.G).Select(g => new { g.Key, V = r.Parts.Where(p => p.ItemId == g.Key).Select(p => g.Count()).FirstOrDefault() }));
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.G).Select(g => new { g.Key, V = r.Parts.All(p => p.Q <= g.Count()) }));
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.N, i => i.S).Select(g => new { g.Key, V = r.Parts.Count(p => p.Q == g.LongCount()), A = r.Parts.Count(p => g.Any() && p.Q > 1) }));
        await AssertSameAsLinqAsync(r => r.Parts.GroupBy(p => p.Item).Select(g => new { g.Key.Id, C = g.Count() })
            .Select(x => new { x.Id, N = r.Parts.Count(p => p.Q == x.C) }));
    }

    [Fact]
    public async Task Count_of_a_group_inside_a_subquery_counts_rows_without_a_match()
    {
        await AssertSameAsLinqAsync(r => r.Parts.Where(p => p.Q == 1).RightJoin(r.Items, p => p.ItemId, i => i.Id, (p, i) => i.G)
            .GroupBy(g => g).Select(g => new { g.Key, V = r.Parts.Count(p => p.Q == g.Count()) }));
        await AssertSameAsLinqAsync(r => r.Parts.Select(p => p.ItemId).RightJoin(r.Items, id => id, i => i.Id, (id, i) => i.G)
            .GroupBy(g => g).Select(g => new { g.Key, V = r.Parts.Count(p => p.Q == g.Count()) }));
        await AssertSameAsLinqAsync(r => r.Parts.Select(p => p.ItemId).RightJoin(r.Items, id => id, i => i.Id, (id, i) => new { i.G, i.Id }).OrderBy(x => x.Id).Take(9)
            .GroupBy(x => x.G).Select(g => new { g.Key, V = r.Parts.Count(p => p.Q == g.Count()) }));
        await AssertSameAsLinqAsync(r => r.Items.SelectMany(i => r.Parts.Where(p => p.ItemId == i.Id).DefaultIfEmpty(), (i, p) => p == null ? 0 : p.C)
            .GroupBy(c => c).Select(g => new { g.Key, V = r.Parts.Count(p => p.Q == g.Count()) }));
        await AssertSameAsLinqAsync(r => r.Parts.Where(p => p.Q > 9).DefaultIfEmpty().Select(p => p == null ? 0 : p.C)
            .GroupBy(c => c).Select(g => new { g.Key, V = r.Parts.Count(p => p.Q <= g.Count()) }));
    }

    [Fact]
    public async Task Computed_key_of_a_group_can_be_read_in_a_subquery()
    {
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.H % 3).Select(g => new { g.Key, N = g.Count(), S = g.Sum(i => i.C), V = r.Parts.Count(p => p.Q > g.Key) }));
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.H % 3).Where(g => r.Parts.Count(p => p.Q > g.Key) > 3).Select(g => g.Key));
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => new { R = i.H % 3, i.G }).Where(g => g.Count() < 3).OrderBy(g => r.Parts.Count(p => p.Q > g.Key.R)).Select(g => new { g.Key.R, g.Key.G, M = g.Max(i => i.M) }));
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.H % 3, (key, g) => new { Key = key, N = g.Count(), V = r.Parts.Count(p => p.Q > key) }));
    }

    [Fact]
    public async Task Navigation_from_an_entity_key_can_be_read()
    {
        await AssertSameAsLinqAsync(r => r.Parts.GroupBy(p => p.Item).Select(g => new { g.Key.Id, Parent = g.Key.Parent == null ? null : g.Key.Parent.S, N = g.Count(), M = g.Max(p => p.Q) }));
        await AssertSameAsLinqAsync(r => r.Parts.GroupBy(p => p.Item).Where(g => g.Key.Parent != null && g.Key.Parent.H == 9).Select(g => new { g.Key.Id, N = g.Count() }));
        await AssertSameAsLinqAsync(r => r.Parts.GroupBy(p => p.Item).Select(g => new { K = g.Key, N = g.Count() }).Where(x => x.K.Parent != null).Select(x => new { x.K.Parent!.H, x.N }));
    }
}
