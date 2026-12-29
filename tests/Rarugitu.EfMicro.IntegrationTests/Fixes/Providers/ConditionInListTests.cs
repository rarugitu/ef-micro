using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>
/// A condition as the item of <c>Contains</c>: without parentheses PostgreSQL read <c>a OR b = ANY (@p)</c> as
/// <c>a OR (b = ANY (@p))</c>, which matched (and deleted) other rows, and rejected <c>x &gt; 2 = ANY (@p)</c>.
/// </summary>
public abstract class ConditionInListTests(TypesFixture fixture) : ProviderTestBase(fixture)
{
    public static readonly TheoryData<bool[]> Lists = [new bool[0], new[] { false }, new[] { true }, new[] { true, false }];

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task A_condition_is_one_item(bool[] list)
    {
        await SameIdsAsync(r => list.Contains(r.A || r.B));
        await SameIdsAsync(r => !list.Contains(r.A || r.B));
        await SameIdsAsync(r => list.Contains(r.A && r.B));
        await SameIdsAsync(r => list.Contains(!r.A));
        await SameIdsAsync(r => list.Contains(r.Id > 2));
        await SameIdsAsync(r => !list.Contains(r.Id > 2));
        await SameIdsAsync(r => list.Contains(r.Id == 2));
        await SameIdsAsync(r => list.Contains(r.Note == null));
        await SameIdsAsync(r => list.Contains(r.Code.StartsWith("k")));
        await SameIdsAsync(r => list.Contains(new[] { 1, 2 }.Contains(r.Id)));
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task A_comparison_with_null_is_a_false_item(bool[] list)
    {
        await SameIdsAsync(r => list.Contains(r.N > 2));
        await SameIdsAsync(r => !list.Contains(r.N > 2));
        await SameIdsAsync(r => list.Contains(r.A && r.C == false));
        await SameIdsAsync(r => list.Contains(r.Code.StartsWith("k") || r.N == 3));
        await SameIdsAsync(r => new[] { false }.Contains(r.N > 2));
        await SameIdsAsync(r => !new[] { false }.Contains(r.N > 2));
        await SameAsync(r => list.Contains(r.N > 2));
    }

    [Fact]
    public async Task A_nullable_condition_is_one_item()
    {
        foreach (var list in new List<bool?>[] { [], [null], [false], [true, null], [false, null] })
        {
            await SameIdsAsync(r => list.Contains(r.C | r.B));
            await SameIdsAsync(r => !list.Contains(r.C | r.B));
        }
    }

    [Fact]
    public async Task Literal_lists_and_subqueries_take_a_condition()
    {
        await using var db = Db();

        await SameIdsAsync(r => new[] { false }.Contains(r.A || r.B));
        await SameIdsAsync(r => !new[] { false }.Contains(r.A || r.B));
        Assert.Equal([2], await db.PvRows.Where(r => db.PvRows.Where(x => x.Id == 2).Select(x => x.A).Contains(r.A || r.B)).Select(r => r.Id).ToListAsync(Ct));
        Assert.Equal([1, 2], await db.PvRows.Where(r => db.PvRows.Where(x => x.Id == 2).Select(x => x.A).Contains(r.Id > 2)).OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task A_delete_removes_only_the_matching_rows()
    {
        await using var db = Db();
        var no = new[] { false };
        await using var transaction = await db.BeginTransactionAsync(Ct);

        Assert.Equal(1, await db.PvRows.Where(r => no.Contains(r.A || r.B)).ExecuteDeleteAsync(Ct));
        Assert.Equal([1, 3], await db.PvRows.OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(Ct));
        await transaction.RollbackAsync(Ct);
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlConditionInListTests(TypesPostgreSqlFixture fixture) : ConditionInListTests(fixture);

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerConditionInListTests(TypesSqlServerFixture fixture) : ConditionInListTests(fixture);
