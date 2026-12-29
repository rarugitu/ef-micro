namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

/// <summary>Values compared with the elements of a list in memory or of an array built from columns.</summary>
public abstract class LocalCollectionTests(QexprFixture fixture) : CastTestBase(fixture)
{
    [Fact]
    public async Task Any_and_All_compare_elements_with_columns_of_a_convertible_type()
    {
        List<int> ints = [1, 5];
        List<int?> nullableInts = [0, null];
        List<QxState> states = [QxState.Paid, QxState.Shipped];
        List<QxState?> nullableStates = [QxState.Paid, null];
        List<QxLevel> levels = [QxLevel.Low];
        List<byte> bytes = [1, 200];
        List<int> none = [];
        await SameRowsAsync(
            c => ints.Any(x => x == c.OptRank),
            c => ints.Any(x => c.OptRank == x),
            c => ints.All(x => x != c.OptRank),
            c => ints.Any(x => x == c.Rank),
            c => nullableInts.Any(x => x == c.OptRank),
            c => nullableInts.Any(x => x == c.Rank),
            c => nullableInts.All(x => x != c.OptRank),
            c => states.Any(x => x == c.State),
            c => states.All(x => x != c.State),
            c => states.All(x => !(x == c.State)),
            c => states.Any(x => x == c.OptState),
            c => states.All(x => x != c.OptState),
            c => states.Any(x => x == c.TextState),
            c => states.All(x => x != c.OptTextState),
            c => nullableStates.Any(x => x == c.OptState),
            c => nullableStates.Any(x => x == c.State),
            c => nullableStates.All(x => x != c.OptState),
            c => levels.Any(x => x == c.Level),
            c => levels.All(x => x != c.OptLevel),
            c => bytes.Any(x => x == c.SmallRank),
            c => none.Any(x => x == c.OptRank),
            c => none.All(x => x != c.OptRank),
            c => new[] { QxState.Paid }.Any(x => x == c.OptState));
    }

    [Fact]
    public async Task An_array_with_columns_compares_each_element()
    {
        var five = 5;
        await SameRowsAsync(
            c => new[] { c.Id, 5 }.Contains(5),
            c => new[] { c.Id, c.Rank }.Contains(five),
            c => !new[] { c.Id, c.Rank }.Contains(five),
            c => new[] { c.OptRank, 3 }.Contains(c.M),
            c => new[] { c.OptRank, null }.Contains(c.M),
            c => !new[] { c.OptRank, 3 }.Contains(c.M),
            c => new[] { c.State, QxState.Paid }.Contains((QxState)c.Rank),
            c => new List<int> { c.Id, 5 }.Contains(c.Rank),
            c => new[] { c.Note, "3" }.Contains("a"),
            c => new[] { c.Id, 5 }.Any(x => x == c.Rank));
        await SameValuesAsync(q => q.Select(c => new[] { c.Id, five }.Contains(c.Rank)));
    }

    [Fact]
    public async Task The_length_of_a_copied_navigation_is_its_count()
    {
        await SameRowsAsync(
            c => c.Items.ToArray().Length == 2,
            c => c.Items.Where(i => i.Level == QxLevel.Mid).ToArray().Length > 0);
        await SameValuesAsync(q => q.Select(c => new { c.Id, N = c.Items.ToArray().Length }));
    }
}

[Collection(QexprPostgreSqlCollection.Name)]
public sealed class LocalCollectionTests_PostgreSql(QexprPostgreSqlFixture fixture) : LocalCollectionTests(fixture);

[Collection(QexprSqlServerCollection.Name)]
public sealed class LocalCollectionTests_SqlServer(QexprSqlServerFixture fixture) : LocalCollectionTests(fixture);
