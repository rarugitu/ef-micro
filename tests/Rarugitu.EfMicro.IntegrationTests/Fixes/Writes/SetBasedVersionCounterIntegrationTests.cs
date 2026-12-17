using System.Globalization;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>W-7: ExecuteUpdate increments version counters, so a stale UpdateAsync afterwards is a conflict (CON-2).</summary>
public abstract class SetBasedVersionCounterIntegrationTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    private Task<int> InsertAsync(string table, string name, long version)
        => Fixture.InsertRawAsync(table, new Dictionary<string, string> { ["Name"] = WritesFixFixture.Lit(name), ["Version"] = version.ToString(CultureInfo.InvariantCulture) }, Ct);

    private async Task<long> VersionAsync(string table, int id)
        => Convert.ToInt64(await Fixture.ScalarAsync($"SELECT {Fixture.Q("Version")} FROM {Fixture.Q(table)} WHERE {Fixture.Q("Id")} = {id}", Ct), CultureInfo.InvariantCulture);

    [Fact]
    public async Task Stale_UpdateAsync_after_ExecuteUpdate_throws_a_concurrency_conflict()
    {
        var id = await InsertAsync("WfxVersioned", Unique("ver"), 0);
        await using var reader = Fixture.Context();
        var stale = await reader.WfxVersioned.SingleAsync(v => v.Id == id, Ct);

        await using (var other = Fixture.Context())
        {
            Assert.Equal(1, await other.WfxVersioned.Where(v => v.Id == id).ExecuteUpdateAsync(s => s.SetProperty(v => v.Note, "set-based"), Ct));
        }

        Assert.Equal(1, await VersionAsync("WfxVersioned", id));
        stale.Note = "lost update";
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => reader.WfxVersioned.UpdateAsync(stale, Ct));
        Assert.Equal("set-based", (string?)await Fixture.ScalarAsync($"SELECT {Fixture.Q("Note")} FROM {Fixture.Q("WfxVersioned")} WHERE {Fixture.Q("Id")} = {id}", Ct));
    }

    [Fact]
    public async Task An_explicit_SetProperty_of_the_counter_wins()
    {
        var id = await InsertAsync("WfxVersioned", Unique("ver"), 3);
        await using var db = Fixture.Context();

        await db.WfxVersioned.Where(v => v.Id == id).ExecuteUpdateAsync(s => s.SetProperty(v => v.Version, 10).SetProperty(v => v.Note, "n"), Ct);
        Assert.Equal(10, await VersionAsync("WfxVersioned", id));

        await db.WfxVersioned.Where(v => v.Id == id).ExecuteUpdateAsync(s => s.SetProperty(v => v.Version, v => v.Version + 5), Ct);
        Assert.Equal(15, await VersionAsync("WfxVersioned", id));
    }

    [Fact]
    public async Task Long_counters_and_paged_updates_increment_once_per_row()
    {
        var name = Unique("big");
        var first = await InsertAsync("WfxBigVersioned", name, 7);
        var second = await InsertAsync("WfxBigVersioned", name, 100);
        await using var db = Fixture.Context();

        Assert.Equal(2, await db.WfxBigVersioned.Where(v => v.Name == name).OrderBy(v => v.Id).Take(5).ExecuteUpdateAsync(s => s.SetProperty(v => v.Name, name + "!"), Ct));

        Assert.Equal(8, await VersionAsync("WfxBigVersioned", first));
        Assert.Equal(101, await VersionAsync("WfxBigVersioned", second));
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlSetBasedVersionCounterIntegrationTests(PostgreSqlWritesFixFixture fixture) : SetBasedVersionCounterIntegrationTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerSetBasedVersionCounterIntegrationTests(SqlServerWritesFixFixture fixture) : SetBasedVersionCounterIntegrationTests(fixture);
