using System.Data.Common;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>W-13: inserts check their row count when nothing is read back; failed ranges name the failing entity.</summary>
public abstract class InsertResultIntegrationTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    private static int NewId() => Random.Shared.Next(10_000_000, int.MaxValue - 100);

    private Task<long> CountClientKeysAsync(params int[] ids)
        => Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("WfxClientKeys")} WHERE {Fixture.Q("Id")} IN ({string.Join(", ", ids)})", Ct);

    [Fact]
    public async Task Inserts_without_read_back_succeed()
    {
        var id = NewId();
        await using var db = Fixture.Context();

        await db.WfxClientKeys.InsertAsync(new WfxClientKey { Id = id, Name = "one" }, Ct);
        await db.WfxClientKeys.InsertRangeAsync([new WfxClientKey { Id = id + 1, Name = "a" }, new WfxClientKey { Id = id + 2, Name = "b" }, new WfxClientKey { Id = id + 3, Name = "c" }], Ct);

        Assert.Equal(4, await CountClientKeysAsync(id, id + 1, id + 2, id + 3));
    }

    [Fact]
    public async Task A_failed_range_names_the_entity_whose_statement_failed()
    {
        await using var db = Fixture.Context();
        var batch = Unique("idx");
        var customer = new WfxCustomer { Name = batch };
        await db.WfxCustomers.InsertAsync(customer, Ct);
        var orders = Enumerable.Range(0, 5).Select(i => new WfxOrder { CustomerId = customer.Id, Batch = batch, Total = i == 3 ? -1 : i }).ToArray();

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.WfxOrders.InsertRangeAsync(orders, Ct));

        Assert.Equal(3, error.EntityIndex);
        Assert.Equal([(object?)0], error.KeyValues);
        Assert.Contains("the 'WfxOrder' at index 3 of the range", error.Message, StringComparison.Ordinal);
        Assert.IsAssignableFrom<DbException>(error.InnerException);
        Assert.Equal(0, await Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("WfxOrders")} WHERE {Fixture.Q("Batch")} = {WritesFixFixture.Lit(batch)}", Ct));
    }

    [Fact]
    public async Task A_failed_range_without_read_back_names_the_entity_when_the_provider_reports_it()
    {
        var id = NewId();
        await using var db = Fixture.Context();
        await db.WfxClientKeys.InsertAsync(new WfxClientKey { Id = id + 2, Name = "taken" }, Ct);

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.WfxClientKeys.InsertRangeAsync(
            [new WfxClientKey { Id = id, Name = "a" }, new WfxClientKey { Id = id + 1, Name = "b" }, new WfxClientKey { Id = id + 2, Name = "dup" }], Ct));

        Assert.IsAssignableFrom<DbException>(error.InnerException);
        if (Fixture.IsSqlServer)
        {
            // Each INSERT selects its row count, so the failing statement is known.
            Assert.Equal(2, error.EntityIndex);
            Assert.Equal([(object?)(id + 2)], error.KeyValues);
        }
        else
        {
            // One ExecuteNonQuery for the whole batch: PostgreSQL does not say which statement failed.
            Assert.Null(error.EntityIndex);
            Assert.Empty(error.KeyValues);
        }

        Assert.Equal(0, await CountClientKeysAsync(id, id + 1));
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlInsertResultIntegrationTests(PostgreSqlWritesFixFixture fixture) : InsertResultIntegrationTests(fixture)
{
    [Fact]
    public async Task InsertAsync_of_a_row_a_BEFORE_trigger_skips_throws()
    {
        var id = NewIdForSkip();
        await using var db = Fixture.Context();

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.WfxClientKeys.InsertAsync(new WfxClientKey { Id = id, Name = "skip" }, Ct));

        Assert.Contains("the database inserted 0 rows instead of 1", error.Message, StringComparison.Ordinal);
        Assert.Equal([(object?)id], error.KeyValues);
    }

    [Fact]
    public async Task InsertRangeAsync_with_a_row_a_BEFORE_trigger_skips_throws_and_stores_nothing()
    {
        var id = NewIdForSkip();
        await using var db = Fixture.Context();

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.WfxClientKeys.InsertRangeAsync(
            [new WfxClientKey { Id = id, Name = "a" }, new WfxClientKey { Id = id + 1, Name = "skip" }, new WfxClientKey { Id = id + 2, Name = "c" }], Ct));

        Assert.Contains("the database inserted 2 rows instead of 3", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await Fixture.CountAsync($"SELECT COUNT(*) FROM \"WfxClientKeys\" WHERE \"Id\" IN ({id}, {id + 1}, {id + 2})", Ct));
    }

    private static int NewIdForSkip() => Random.Shared.Next(10_000_000, int.MaxValue - 100);
}

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerInsertResultIntegrationTests(SqlServerWritesFixFixture fixture) : InsertResultIntegrationTests(fixture)
{
    [Fact]
    public async Task Inserts_without_read_back_succeed_under_NOCOUNT()
    {
        var id = Random.Shared.Next(10_000_000, int.MaxValue - 100);
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SET NOCOUNT ON;";
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using var db = Fixture.Context(connection);
        await db.WfxClientKeys.InsertAsync(new WfxClientKey { Id = id, Name = "one" }, Ct);
        await db.WfxClientKeys.InsertRangeAsync([new WfxClientKey { Id = id + 1, Name = "a" }, new WfxClientKey { Id = id + 2, Name = "b" }], Ct);

        Assert.Equal(3, await Fixture.CountAsync($"SELECT COUNT(*) FROM [WfxClientKeys] WHERE [Id] IN ({id}, {id + 1}, {id + 2})", Ct));
    }
}
