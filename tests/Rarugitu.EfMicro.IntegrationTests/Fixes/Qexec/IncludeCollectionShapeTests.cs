using System.Collections.ObjectModel;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexec;

/// <summary>
/// M-2: Include fills every collection navigation shape the model accepts (through the generated collection factory):
/// <c>IEnumerable&lt;T&gt;</c>/<c>IReadOnlyList&lt;T&gt;</c> initialised with <c>[]</c>, null <c>Collection&lt;T&gt;</c> and
/// <c>ObservableCollection&lt;T&gt;</c>, a read-only wrapper over a backing field, arrays and get-only auto-properties;
/// in single and split queries and through inverse fix-up of reference Includes.
/// </summary>
public abstract class IncludeCollectionShapeTests(QexecFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<bool> Modes => new() { false, true };

    private static readonly string[] Expected = [.. QxSeed.Shapes.Select(s => $"{s.Parent}:[{string.Join(",", s.Kids)}]")];

    private static IQueryable<T> Mode<T>(IQueryable<T> query, bool split)
        where T : class
        => split ? query.AsSplitQuery() : query.AsSingleQuery();

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task IEnumerable_initialised_with_an_empty_array(bool split)
    {
        await using var db = fixture.Shapes();
        var parents = await Mode(db.QxEnumParents.Include(p => p.Kids), split).OrderBy(p => p.Id).ToListAsync(Ct);
        AssertLoaded(parents, p => p.Id, p => p.Kids, k => k.Id, k => k.Parent);
        var kids = await db.QxEnumKids.Include(k => k.Parent).OrderBy(k => k.Id).ToListAsync(Ct);
        AssertFixedUp(kids, k => k.Id, k => k.Parent, p => p.Id, p => p.Kids);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task IReadOnlyList_initialised_with_an_empty_array(bool split)
    {
        await using var db = fixture.Shapes();
        var parents = await Mode(db.QxRoListParents.Include(p => p.Kids), split).OrderBy(p => p.Id).ToListAsync(Ct);
        AssertLoaded(parents, p => p.Id, p => p.Kids, k => k.Id, k => k.Parent);
        var kids = await db.QxRoListKids.Include(k => k.Parent).OrderBy(k => k.Id).ToListAsync(Ct);
        AssertFixedUp(kids, k => k.Id, k => k.Parent, p => p.Id, p => p.Kids);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Null_Collection(bool split)
    {
        await using var db = fixture.Shapes();
        var parents = await Mode(db.QxCollParents.Include(p => p.Kids), split).OrderBy(p => p.Id).ToListAsync(Ct);
        AssertLoaded(parents, p => p.Id, p => p.Kids, k => k.Id, k => k.Parent);
        Assert.All(parents, p => Assert.IsType<Collection<QxCollKid>>(p.Kids));
        var kids = await db.QxCollKids.Include(k => k.Parent).OrderBy(k => k.Id).ToListAsync(Ct);
        AssertFixedUp(kids, k => k.Id, k => k.Parent, p => p.Id, p => p.Kids);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Null_ObservableCollection(bool split)
    {
        await using var db = fixture.Shapes();
        var parents = await Mode(db.QxObsParents.Include(p => p.Kids), split).OrderBy(p => p.Id).ToListAsync(Ct);
        AssertLoaded(parents, p => p.Id, p => p.Kids, k => k.Id, k => k.Parent);
        Assert.All(parents, p => Assert.IsType<ObservableCollection<QxObsKid>>(p.Kids));
        var kids = await db.QxObsKids.Include(k => k.Parent).OrderBy(k => k.Id).ToListAsync(Ct);
        AssertFixedUp(kids, k => k.Id, k => k.Parent, p => p.Id, p => p.Kids);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Read_only_wrapper_over_a_backing_field(bool split)
    {
        await using var db = fixture.Shapes();
        var parents = await Mode(db.QxWrapParents.Include(p => p.Kids), split).OrderBy(p => p.Id).ToListAsync(Ct);
        AssertLoaded(parents, p => p.Id, p => p.Kids, k => k.Id, k => k.Parent);
        var kids = await db.QxWrapKids.Include(k => k.Parent).OrderBy(k => k.Id).ToListAsync(Ct);
        AssertFixedUp(kids, k => k.Id, k => k.Parent, p => p.Id, p => p.Kids);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Array(bool split)
    {
        await using var db = fixture.Shapes();
        var parents = await Mode(db.QxArrParents.Include(p => p.Kids), split).OrderBy(p => p.Id).ToListAsync(Ct);
        AssertLoaded(parents, p => p.Id, p => p.Kids, k => k.Id, k => k.Parent);
        Assert.All(parents, p => Assert.IsType<QxArrKid[]>(p.Kids));
        var kids = await db.QxArrKids.Include(k => k.Parent).OrderBy(k => k.Id).ToListAsync(Ct);
        AssertFixedUp(kids, k => k.Id, k => k.Parent, p => p.Id, p => p.Kids);

        // Streaming: each parent is complete when it is returned.
        var streamed = new List<string>();
        await foreach (var parent in Mode(db.QxArrParents.Include(p => p.Kids), split).OrderBy(p => p.Id).AsAsyncEnumerable().WithCancellation(Ct))
        {
            streamed.Add($"{parent.Id}:[{string.Join(",", parent.Kids.Select(k => k.Id))}]");
        }

        Assert.Equal(Expected, streamed);
        var single = await Mode(db.QxArrParents.Include(p => p.Kids), split).SingleAsync(p => p.Id == 1, Ct);
        Assert.Equal([10, 11], single.Kids.Select(k => k.Id));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Get_only_auto_property(bool split)
    {
        await using var db = fixture.Shapes();
        var parents = await Mode(db.QxGetOnlyParents.Include(p => p.Kids), split).OrderBy(p => p.Id).ToListAsync(Ct);
        AssertLoaded(parents, p => p.Id, p => p.Kids, k => k.Id, k => k.Parent);
        var kids = await db.QxGetOnlyKids.Include(k => k.Parent).OrderBy(k => k.Id).ToListAsync(Ct);
        AssertFixedUp(kids, k => k.Id, k => k.Parent, p => p.Id, p => p.Kids);
    }

    [Fact]
    public async Task Client_projection_over_an_included_array()
    {
        await using var db = fixture.Shapes();
        var counts = await db.QxArrParents.AllowClientEvaluation().Include(p => p.Kids).OrderBy(p => p.Id).Select(p => new { p.Id, N = Count(p) }).ToListAsync(Ct);
        Assert.Equal(QxSeed.Shapes.Select(s => new { Id = s.Parent, N = s.Kids.Length }), counts);
    }

    private static int Count(QxArrParent parent) => parent.Kids.Length;

    /// <summary>Every parent holds its kids in key order, and each kid points back at its parent instance.</summary>
    private static void AssertLoaded<TParent, TKid>(List<TParent> parents, Func<TParent, int> id, Func<TParent, IEnumerable<TKid>?> kids, Func<TKid, int> kidId, Func<TKid, TParent?> parentOf)
        where TParent : class
    {
        Assert.Equal(Expected, parents.Select(p => $"{id(p)}:[{string.Join(",", kids(p)!.Select(kidId).Order())}]"));
        Assert.All(parents, p => Assert.All(kids(p)!, k => Assert.Same(p, parentOf(k))));
    }

    /// <summary>A reference Include adds each kid to its (shared) parent's collection.</summary>
    private static void AssertFixedUp<TParent, TKid>(List<TKid> kids, Func<TKid, int> id, Func<TKid, TParent?> parentOf, Func<TParent, int> parentId, Func<TParent, IEnumerable<TKid>?> kidsOf)
        where TParent : class
    {
        var expected = QxSeed.Shapes.SelectMany(s => s.Kids.Select(k => (Kid: k, Parent: s.Parent, Siblings: s.Kids))).ToList();
        Assert.Equal(expected.Select(e => e.Kid), kids.Select(id));
        foreach (var kid in kids)
        {
            var parent = parentOf(kid)!;
            var siblings = expected.Single(e => e.Kid == id(kid)).Siblings;
            Assert.Equal(expected.Single(e => e.Kid == id(kid)).Parent, parentId(parent));
            Assert.Equal(siblings, kidsOf(parent)!.Select(id).Order());
            Assert.Contains(kid, kidsOf(parent)!);
        }
    }
}

[Collection(PostgreSqlQexecCollection.Name)]
public sealed class PostgreSqlIncludeCollectionShapeTests(PostgreSqlQexecFixture fixture) : IncludeCollectionShapeTests(fixture);

[Collection(SqlServerQexecCollection.Name)]
public sealed class SqlServerIncludeCollectionShapeTests(SqlServerQexecFixture fixture) : IncludeCollectionShapeTests(fixture);
