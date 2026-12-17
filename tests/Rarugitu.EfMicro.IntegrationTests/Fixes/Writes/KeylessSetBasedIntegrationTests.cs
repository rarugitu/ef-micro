namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>W-10: keyless entity types are read-only for set-based writes too (PRD MAP-8).</summary>
public abstract class KeylessSetBasedIntegrationTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    [Fact]
    public async Task ExecuteDelete_and_ExecuteUpdate_on_a_keyless_table_throw_and_change_nothing()
    {
        var name = Unique("keyless");
        await Fixture.ExecuteAsync($"INSERT INTO {Fixture.Q("WfxKeylessRows")} ({Fixture.Q("Value")}, {Fixture.Q("Name")}) VALUES (1, {WritesFixFixture.Lit(name)})", Ct);
        await using var db = Fixture.Context();

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.WfxKeylessRows.Where(r => r.Name == name).ExecuteDeleteAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.WfxKeylessRows.Where(r => r.Name == name).ExecuteUpdateAsync(s => s.SetProperty(r => r.Value, 2), Ct));

        var rows = await db.WfxKeylessRows.Where(r => r.Name == name).ToListAsync(Ct);
        Assert.Equal(1, Assert.Single(rows).Value);
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlKeylessSetBasedIntegrationTests(PostgreSqlWritesFixFixture fixture) : KeylessSetBasedIntegrationTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerKeylessSetBasedIntegrationTests(SqlServerWritesFixFixture fixture) : KeylessSetBasedIntegrationTests(fixture);
