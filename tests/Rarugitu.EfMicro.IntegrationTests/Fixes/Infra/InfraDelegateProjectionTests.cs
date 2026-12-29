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

    private static string Shout(string text, string end) => text + end;

    private static Expression<Func<string>> Build(Expression<Func<string>> expression) => expression;

    private static string Run(Func<string> run) => run();
}

[Collection(PostgreSqlInfraCollection.Name)]
public sealed class PostgreSqlInfraDelegateProjectionTests(PostgreSqlInfraFixture fixture) : InfraDelegateProjectionTests(fixture);

[Collection(SqlServerInfraCollection.Name)]
public sealed class SqlServerInfraDelegateProjectionTests(SqlServerInfraFixture fixture) : InfraDelegateProjectionTests(fixture);
