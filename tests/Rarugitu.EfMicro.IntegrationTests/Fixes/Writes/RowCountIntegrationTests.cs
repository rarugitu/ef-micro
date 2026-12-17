using System.Data.Common;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>
/// W-3: concurrency conflicts are detected from the statement's own row count, not the ADO.NET rows-affected value,
/// which counts rows written by triggers (and is -1 under SQL Server's SET NOCOUNT ON).
/// </summary>
public abstract class RowCountIntegrationTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    private Task<int> InsertTriggeredAsync(string name, int version)
        => Fixture.InsertRawAsync("WfxTriggered", new Dictionary<string, string> { ["Name"] = WritesFixFixture.Lit(name), ["Version"] = version.ToString(System.Globalization.CultureInfo.InvariantCulture) }, Ct);

    private Task<int> InsertVersionedAsync(string name, int version)
        => Fixture.InsertRawAsync("WfxVersioned", new Dictionary<string, string> { ["Name"] = WritesFixFixture.Lit(name), ["Version"] = version.ToString(System.Globalization.CultureInfo.InvariantCulture) }, Ct);

    private Task BumpVersionAsync(string table, int id)
        => Fixture.ExecuteAsync($"UPDATE {Fixture.Q(table)} SET {Fixture.Q("Version")} = {Fixture.Q("Version")} + 1 WHERE {Fixture.Q("Id")} = {id}", Ct);

    [Fact]
    public async Task Stale_update_on_a_table_whose_trigger_writes_rows_throws()
    {
        var id = await InsertTriggeredAsync(Unique("trg"), 0);
        await using var db = Fixture.Context();
        var stale = await db.WfxTriggered.SingleAsync(t => t.Id == id, Ct);
        await BumpVersionAsync("WfxTriggered", id);

        stale.Name = "lost update";
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxTriggered.UpdateAsync(stale, Ct));

        Assert.Equal(0, stale.Version);
        Assert.NotEqual("lost update", (string?)await Fixture.ScalarAsync($"SELECT {Fixture.Q("Name")} FROM {Fixture.Q("WfxTriggered")} WHERE {Fixture.Q("Id")} = {id}", Ct));
    }

    [Fact]
    public async Task Stale_delete_on_a_table_whose_trigger_writes_rows_throws()
    {
        var id = await InsertTriggeredAsync(Unique("trg"), 0);
        await using var db = Fixture.Context();
        var stale = await db.WfxTriggered.SingleAsync(t => t.Id == id, Ct);
        await BumpVersionAsync("WfxTriggered", id);

        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxTriggered.DeleteAsync(stale, Ct));

        Assert.Equal(1, await Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("WfxTriggered")} WHERE {Fixture.Q("Id")} = {id}", Ct));
    }

    [Fact]
    public async Task Update_on_a_table_with_a_trigger_succeeds_and_increments_the_version()
    {
        var id = await InsertTriggeredAsync(Unique("trg"), 0);
        await using var db = Fixture.Context();
        var row = await db.WfxTriggered.SingleAsync(t => t.Id == id, Ct);

        row.Name = Unique("renamed");
        await db.WfxTriggered.UpdateAsync(row, Ct);

        Assert.Equal(1, row.Version);
        Assert.Equal(row.Name, (string?)await Fixture.ScalarAsync($"SELECT {Fixture.Q("Name")} FROM {Fixture.Q("WfxTriggered")} WHERE {Fixture.Q("Id")} = {id}", Ct));
    }

    [Fact]
    public async Task Set_based_writes_on_a_table_with_a_trigger_return_only_their_own_rows()
    {
        var name = Unique("trg");
        await InsertTriggeredAsync(name, 0);
        await InsertTriggeredAsync(name, 0);
        await using var db = Fixture.Context();

        Assert.Equal(2, await db.WfxTriggered.Where(t => t.Name == name).ExecuteUpdateAsync(s => s.SetProperty(t => t.Version, 5), Ct));
        Assert.Equal(0, await db.WfxTriggered.Where(t => t.Name == "no such row " + name).ExecuteUpdateAsync(s => s.SetProperty(t => t.Version, 5), Ct));
        Assert.Equal(2, await db.WfxTriggered.Where(t => t.Name == name).ExecuteDeleteAsync(Ct));
        Assert.Equal(0, await db.WfxTriggered.Where(t => t.Name == name).ExecuteDeleteAsync(Ct));
    }

    /// <summary>A connection with SET NOCOUNT ON (SQL Server), on which the driver reports -1 rows affected.</summary>
    protected async Task<DbConnection> OpenNoCountConnectionAsync()
    {
        var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SET NOCOUNT ON;";
        await command.ExecuteNonQueryAsync(Ct);
        return connection;
    }

    protected async Task Stale_update_and_delete_under_NOCOUNT_throw_core()
    {
        var id = await InsertVersionedAsync(Unique("nc"), 0);
        await using var connection = await OpenNoCountConnectionAsync();
        await using var db = Fixture.Context(connection);
        var stale = await db.WfxVersioned.SingleAsync(v => v.Id == id, Ct);
        await BumpVersionAsync("WfxVersioned", id);

        stale.Name = "lost update";
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxVersioned.UpdateAsync(stale, Ct));
        Assert.Equal(0, stale.Version);
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxVersioned.DeleteAsync(stale, Ct));
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxVersioned.UpdateAsync(new WfxVersioned { Id = int.MaxValue - 7, Name = "x" }, Ct));

        var fresh = await db.WfxVersioned.SingleAsync(v => v.Id == id, Ct);
        fresh.Name = Unique("ok");
        await db.WfxVersioned.UpdateAsync(fresh, Ct);
        Assert.Equal(2, fresh.Version);
        await db.WfxVersioned.DeleteAsync(fresh, Ct);
        Assert.Equal(0, await Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("WfxVersioned")} WHERE {Fixture.Q("Id")} = {id}", Ct));
    }

    protected async Task Set_based_writes_under_NOCOUNT_return_the_row_count_core()
    {
        var name = Unique("nc");
        await InsertVersionedAsync(name, 0);
        await InsertVersionedAsync(name, 0);
        await InsertVersionedAsync(name, 0);
        await using var connection = await OpenNoCountConnectionAsync();
        await using var db = Fixture.Context(connection);

        Assert.Equal(3, await db.WfxVersioned.Where(v => v.Name == name).ExecuteUpdateAsync(s => s.SetProperty(v => v.Note, "n"), Ct));
        Assert.Equal(3, await db.WfxVersioned.Where(v => v.Name == name).ExecuteDeleteAsync(Ct));
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlRowCountIntegrationTests(PostgreSqlWritesFixFixture fixture) : RowCountIntegrationTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerRowCountIntegrationTests(SqlServerWritesFixFixture fixture) : RowCountIntegrationTests(fixture)
{
    [Fact]
    public Task Stale_update_and_delete_under_NOCOUNT_throw() => Stale_update_and_delete_under_NOCOUNT_throw_core();

    [Fact]
    public Task Set_based_writes_under_NOCOUNT_return_the_row_count() => Set_based_writes_under_NOCOUNT_return_the_row_count_core();
}
