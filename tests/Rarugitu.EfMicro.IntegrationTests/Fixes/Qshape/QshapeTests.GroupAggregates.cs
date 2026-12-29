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
}
