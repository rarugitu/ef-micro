using Microsoft.Extensions.DependencyInjection;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Infra;

/// <summary>
/// A-5: a query that combines queryables of two context instances is rejected before it reaches the database; one that
/// combines queryables of one instance returns the rows LINQ to Objects returns. <c>AsNoTracking</c> is a no-op and the
/// context registered by <c>AddMicroContextFactory</c> works.
/// </summary>
public abstract class InfraQueryApiTests(InfraFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Queries_combining_queryables_of_two_context_instances_are_rejected()
    {
        await using var a = fixture.Db();
        await using var b = fixture.Db();
        var groups = b.InfraGroups;

        var captured = await Assert.ThrowsAsync<InvalidOperationException>(
            () => a.InfraItems.Where(i => groups.Any(g => g.Id == i.GroupId && g.Name == "red")).ToListAsync(Ct));
        var concatenated = await Assert.ThrowsAsync<InvalidOperationException>(() => a.InfraItems.Concat(b.InfraItems).CountAsync(Ct));
        var deleted = await Assert.ThrowsAsync<InvalidOperationException>(
            () => a.InfraItems.Where(i => groups.Any(g => g.Id == i.GroupId && g.Name == "none")).ExecuteDeleteAsync(Ct));

        Assert.All([captured, concatenated, deleted], e => Assert.Contains("multiple context instances", e.Message, StringComparison.Ordinal));
        Assert.Equal(30, await a.InfraItems.CountAsync(Ct));
    }

    [Fact]
    public async Task Queries_combining_queryables_of_one_context_instance_return_the_right_rows()
    {
        await using var db = fixture.Db();
        var groups = db.InfraGroups;

        var expected = InfraSeed.Items.Where(i => InfraSeed.Groups.Any(g => g.Id == i.GroupId && g.Name != "red")).Select(i => i.Id).Order().ToList();
        var actual = await db.InfraItems.Where(i => groups.Any(g => g.Id == i.GroupId && g.Name != "red")).Select(i => i.Id).OrderBy(i => i).ToListAsync(Ct);
        Assert.Equal(expected, actual);

        var joined = await db.InfraItems.AsNoTracking()
            .Join(db.InfraGroups, i => i.GroupId, g => g.Id, (i, g) => new { i.Id, g.Name })
            .OrderBy(x => x.Id)
            .ToListAsync(Ct);
        Assert.Equal(
            InfraSeed.Items.Join(InfraSeed.Groups, i => i.GroupId, g => g.Id, (i, g) => new { i.Id, g.Name }).OrderBy(x => x.Id),
            joined);

        Assert.Equal(60, await db.InfraItems.Concat(db.InfraItems).CountAsync(Ct));
    }

    [Fact]
    public async Task The_context_registered_by_AddMicroContextFactory_queries_the_database()
    {
        fixture.EnsureAvailable();
        var services = new ServiceCollection();
        services.AddMicroContextFactory<InfraFactoryDb>(b => fixture.UseProvider(b));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();

        var db = scope.ServiceProvider.GetRequiredService<InfraFactoryDb>();
        Assert.Equal(InfraSeed.Groups.Select(g => g.Name), await db.InfraGroups.OrderBy(g => g.Id).Select(g => g.Name).ToListAsync(Ct));
    }
}

/// <summary>A context with options of its own type, as dependency injection creates it.</summary>
public sealed class InfraFactoryDb(MicroContextOptions<InfraFactoryDb> options) : MicroContext(options)
{
    public MicroSet<InfraGroup> InfraGroups { get; set; } = null!;
}

[Collection(PostgreSqlInfraCollection.Name)]
public sealed class PostgreSqlInfraQueryApiTests(PostgreSqlInfraFixture fixture) : InfraQueryApiTests(fixture);

[Collection(SqlServerInfraCollection.Name)]
public sealed class SqlServerInfraQueryApiTests(SqlServerInfraFixture fixture) : InfraQueryApiTests(fixture);
