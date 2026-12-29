using System.Linq.Expressions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Infra;

#pragma warning disable EFM1012 // the queries allow it or are expected to throw

/// <summary>QRY-8: a delegate in the final projection runs after its row was read, with the values of that row.</summary>
public abstract class InfraDelegateProjectionTests(InfraFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_delegate_has_the_values_of_its_row()
    {
        await using var db = fixture.Db();
        var expected = await db.InfraGroups.OrderBy(g => g.Id).Select(g => g.Name).ToListAsync(Ct);

        var lazy = await db.InfraGroups.OrderBy(g => g.Id).Select(g => new Lazy<string>(() => g.Name)).ToListAsync(Ct);
        var shouted = await db.InfraGroups.OrderBy(g => g.Id).AllowClientEvaluation()
            .Select(g => new { g.Id, Run = (Func<string, string>)(end => Shout(g.Name, end)) }).ToListAsync(Ct);
        var called = await db.InfraGroups.OrderBy(g => g.Id).AllowClientEvaluation().Select(g => Run(() => Shout(g.Name, "."))).ToListAsync(Ct);

        var quoted = await db.InfraGroups.OrderBy(g => g.Id).AllowClientEvaluation().Select(g => Build(() => g.Name)).ToListAsync(Ct);

        Assert.Equal(expected, quoted.Select(q => q.Compile()()));
        Assert.Equal(expected, lazy.Select(l => l.Value));
        Assert.Equal(expected.Select(e => e + "!"), shouted.Select(s => s.Run("!")));
        Assert.Equal([1, 2, 3], shouted.Select(s => s.Id));
        Assert.Equal(expected.Select(e => e + "."), called);
    }

    [Fact]
    public async Task A_delegate_that_computes_with_a_row_needs_permission()
    {
        await using var db = fixture.Db();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.InfraGroups.Select(g => new Lazy<string>(() => Shout(g.Name, "!"))).ToListAsync(Ct));

        Assert.Contains("AllowClientEvaluation()", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_delegate_has_the_navigations_an_Include_loads(bool split)
    {
        await using var db = fixture.Db();
        var groups = split ? db.InfraGroups.Include(g => g.Items).OrderBy(g => g.Id).AsSplitQuery() : db.InfraGroups.Include(g => g.Items).OrderBy(g => g.Id);

        var counts = await groups.AllowClientEvaluation().Select(g => new Lazy<int>(() => g.Items.Count)).ToListAsync(Ct);
        var entities = await groups.Select(g => new Lazy<InfraGroup>(() => g)).Take(2).ToListAsync(Ct);
        var items = await db.InfraItems.Include(i => i.Group).ThenInclude(g => g!.Items).OrderBy(i => i.Id).Take(3).AllowClientEvaluation()
            .Select(i => new Lazy<int>(() => i.Group!.Items.Count)).ToListAsync(Ct);

        Assert.Equal([10, 10, 10], counts.Select(c => c.Value));
        Assert.Equal([10, 10], entities.Select(e => e.Value.Items.Count));
        Assert.Equal([10, 10, 10], items.Select(c => c.Value));
    }

    [Fact]
    public async Task A_delegate_in_a_paged_collection_has_the_values_of_both_rows()
    {
        await using var db = fixture.Db();

        var groups = await db.InfraGroups.OrderBy(g => g.Id).AllowClientEvaluation()
            .Select(g => g.Items.OrderBy(i => i.Id).Take(2).Select(i => new Lazy<string>(() => Shout(i.Name, g.Name))).ToList()).ToListAsync(Ct);

        Assert.Equal(["item3red", "item6red", "item1green", "item4green", "item2blue", "item5blue"], groups.SelectMany(g => g).Select(l => l.Value));
    }

    private static string Shout(string text, string end) => text + end;

    private static Expression<Func<string>> Build(Expression<Func<string>> expression) => expression;

    private static string Run(Func<string> run) => run();
}

[Collection(PostgreSqlInfraCollection.Name)]
public sealed class PostgreSqlInfraDelegateProjectionTests(PostgreSqlInfraFixture fixture) : InfraDelegateProjectionTests(fixture);

[Collection(SqlServerInfraCollection.Name)]
public sealed class SqlServerInfraDelegateProjectionTests(SqlServerInfraFixture fixture) : InfraDelegateProjectionTests(fixture);
