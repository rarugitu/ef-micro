namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>W-8: provider errors of ExecuteUpdate/ExecuteDelete are wrapped like entity writes (ARCHITECTURE §7).</summary>
public abstract class SetBasedErrorTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    private async Task<(int CustomerId, string Batch)> SeedOrderAsync()
    {
        var batch = Unique("err");
        await using var db = Fixture.Context();
        var customer = new WfxCustomer { Name = batch };
        await db.WfxCustomers.InsertAsync(customer, Ct);
        await db.WfxOrders.InsertAsync(new WfxOrder { CustomerId = customer.Id, Total = 5, Batch = batch }, Ct);
        return (customer.Id, batch);
    }

    [Fact]
    public async Task ExecuteUpdate_constraint_violation_throws_MicroUpdateException_without_provider_text()
    {
        var (_, batch) = await SeedOrderAsync();
        await using var db = Fixture.Context();

        var error = await Assert.ThrowsAsync<MicroUpdateException>(
            () => db.WfxOrders.Where(o => o.Batch == batch).ExecuteUpdateAsync(s => s.SetProperty(o => o.Total, -1), Ct));

        var inner = Assert.IsAssignableFrom<System.Data.Common.DbException>(error.InnerException);
        Assert.StartsWith("EF Micro: ExecuteUpdate on 'WfxOrder' ('WfxOrders') failed (", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(inner.Message, error.Message, StringComparison.Ordinal);
        Assert.Equal(typeof(WfxOrder), error.EntityType);
        Assert.Empty(error.KeyValues);
        if (!Fixture.IsSqlServer)
        {
            Assert.Contains("SQLSTATE 23514", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ExecuteUpdate_error_text_is_copied_with_sensitive_data_logging()
    {
        var (_, batch) = await SeedOrderAsync();
        await using var db = Fixture.Context(o => o.EnableSensitiveDataLogging());

        var error = await Assert.ThrowsAsync<MicroUpdateException>(
            () => db.WfxOrders.Where(o => o.Batch == batch).ExecuteUpdateAsync(s => s.SetProperty(o => o.Total, -1), Ct));

        Assert.Contains(error.InnerException!.Message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteDelete_foreign_key_violation_throws_MicroUpdateException()
    {
        var (customerId, _) = await SeedOrderAsync();
        await using var db = Fixture.Context();

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.WfxCustomers.Where(c => c.Id == customerId).ExecuteDeleteAsync(Ct));

        Assert.IsAssignableFrom<System.Data.Common.DbException>(error.InnerException);
        Assert.StartsWith("EF Micro: ExecuteDelete on 'WfxCustomer' ('WfxCustomers') failed (", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteUpdate_canceled_while_running_throws_OperationCanceledException()
    {
        var name = Unique("slow");
        var id = await Fixture.InsertRawAsync("WfxSlow", new Dictionary<string, string> { ["Name"] = WritesFixFixture.Lit(name) }, Ct);
        await using var db = Fixture.Context();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => db.WfxSlow.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "slow"), cancellation.Token));
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlSetBasedErrorTests(PostgreSqlWritesFixFixture fixture) : SetBasedErrorTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerSetBasedErrorTests(SqlServerWritesFixFixture fixture) : SetBasedErrorTests(fixture);
