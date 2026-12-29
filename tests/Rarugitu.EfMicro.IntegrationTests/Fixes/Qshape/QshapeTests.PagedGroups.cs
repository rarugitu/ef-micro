namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// A condition on groups after Take or Skip applies to the paged groups: a HAVING clause would filter them before.
public abstract partial class QshapeTests
{
    private const string GroupsNotProjected = "cannot follow GroupBy directly";

    [Fact]
    public async Task Conditions_on_paged_groups_are_translation_errors()
    {
        await AssertUntranslatableAsync(r => r.Items.GroupBy(i => i.G).OrderBy(g => g.Key).Take(1).Where(g => g.Key != 1).Select(g => g.Key), GroupsNotProjected);
        await AssertUntranslatableAsync(r => r.Items.Where(x => r.Items.GroupBy(i => i.G).OrderBy(g => g.Key).Take(1).All(g => g.Key == 1)).Select(x => x.Id), GroupsNotProjected);
        await AssertUntranslatableAsync(r => r.Items.Where(x => r.Items.GroupBy(i => i.G).OrderBy(g => g.Key).Take(1).Any(g => g.Key != 1)).Select(x => x.Id), GroupsNotProjected);
        await AssertUntranslatableAsync(r => r.Items.Where(x => r.Items.GroupBy(i => i.G).OrderBy(g => g.Key).Skip(1).Count(g => g.Count() == 1) == 1).Select(x => x.Id), GroupsNotProjected);
    }

    [Fact]
    public async Task Groups_projected_before_the_condition_can_be_paged()
    {
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.G).OrderBy(g => g.Key).Take(1).Select(g => new { g.Key, N = g.Count() }).Where(g => g.Key != 1));
        await AssertSameAsLinqAsync(r => r.Items.GroupBy(i => i.G).OrderBy(g => g.Key).Skip(1).Select(g => new { g.Key, N = g.Count() }).Where(g => g.N == 1));
        await AssertSameAsLinqAsync(r => r.Items.Select(x => r.Items.GroupBy(i => i.G).OrderBy(g => g.Key).Take(2).Count()));
        await AssertSameAsLinqAsync(r => r.Items.Select(x => r.Items.GroupBy(i => i.G).All(g => g.Count() == 2)));
    }
}
