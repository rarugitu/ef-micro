namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qshape;

// The two sides of a set operation, a join key or a comparison are matched by member, not by the order they are written in.
public abstract partial class QshapeTests
{
    private const string DifferentMembers = "both sides must set the same members";

    [Fact]
    public async Task Initializers_in_another_order_are_matched_by_member()
    {
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new QsXy { X = i.Id, Y = i.H }).Concat(r.Items.Select(i => new QsXy { Y = i.H, X = i.Id })));
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new QsXy { X = i.Id, Y = i.H }).Union(r.Items.Select(i => new QsXy { Y = i.H, X = i.Id })));
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new QsXy { X = i.Id, Y = i.H }).Except(r.Items.Where(i => i.Id > 1).Select(i => new QsXy { Y = i.H, X = i.Id })));
        await AssertSameAsLinqAsync(r => r.Items.Select(i => new { i.Id, P = new QsXy { X = i.Id, Y = i.H } })
            .Concat(r.Items.Select(i => new { i.Id, P = new QsXy { Y = i.H, X = i.Id } })));
        await AssertSameAsLinqAsync(r => r.Items.Join(r.Items, a => new QsXy { X = a.Id, Y = a.H }, b => new QsXy { Y = b.H, X = b.Id }, (a, b) => new { A = a.Id, B = b.Id }));
        await AssertSameAsLinqAsync(r => r.Items.Where(i => new QsXy { X = i.G, Y = i.H } == new QsXy { Y = i.H, X = i.G }).Select(i => i.Id));
    }

    [Fact]
    public async Task Initializers_of_different_members_are_translation_errors()
    {
        await AssertUntranslatableAsync(r => r.Items.Select(i => new QsXy { X = i.Id, Y = i.H }).Concat(r.Items.Select(i => new QsXy { X = i.Id, Z = i.H })), DifferentMembers);
        await AssertUntranslatableAsync(r => r.Items.Join(r.Items, a => new QsXy { X = a.Id, Y = a.H }, b => new QsXy { X = b.Id, Z = b.H }, (a, b) => a.Id), DifferentMembers);
        await AssertUntranslatableAsync(r => r.Items.Where(i => new QsXy { X = i.G, Y = i.H } == new QsXy { X = i.G, Z = i.H }).Select(i => i.Id), DifferentMembers);
    }
}
