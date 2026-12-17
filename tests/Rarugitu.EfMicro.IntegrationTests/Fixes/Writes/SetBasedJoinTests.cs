namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>W-5: ExecuteUpdate/ExecuteDelete whose query joins a derived table (an explicit Where, a global filter).</summary>
public abstract class SetBasedJoinTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    private sealed record Seed(string Batch, WfxCustomer[] Customers, WfxOrder[] Orders);

    /// <summary>Three customers (one blocked, one blocked and deleted, one neither) with two orders each.</summary>
    private async Task<Seed> SeedAsync(string prefix)
    {
        var batch = Unique(prefix);
        await using var db = Fixture.Context();
        WfxCustomer[] customers =
        [
            new() { Name = batch + "-blocked", IsBlocked = true },
            new() { Name = batch + "-blocked-deleted", IsBlocked = true, IsDeleted = true },
            new() { Name = batch + "-fine" },
        ];
        await db.WfxCustomers.InsertRangeAsync(customers, Ct);
        var orders = customers.SelectMany(c => new[]
        {
            new WfxOrder { CustomerId = c.Id, Total = 1, Batch = batch, Customer = c },
            new WfxOrder { CustomerId = c.Id, Total = 2, Batch = batch, Customer = c },
        }).ToArray();
        await db.WfxOrders.InsertRangeAsync(orders, Ct);
        return new Seed(batch, customers, orders);
    }

    private async Task<int[]> RemainingOrderIdsAsync(string batch)
    {
        await using var db = Fixture.Context();
        return [.. (await db.WfxOrders.Where(o => o.Batch == batch).Select(o => o.Id).ToListAsync(Ct)).Order()];
    }

    [Fact]
    public async Task ExecuteDelete_joined_to_a_filtered_subquery_deletes_the_matching_rows()
    {
        var seed = await SeedAsync("del");
        await using var db = Fixture.Context();

        var deleted = await db.WfxOrders.Where(o => o.Batch == seed.Batch)
            .Join(db.WfxCustomers.Where(c => c.IsBlocked), o => o.CustomerId, c => c.Id, (o, c) => o)
            .ExecuteDeleteAsync(Ct);

        var expected = seed.Orders.Where(o => !o.Customer!.IsBlocked).Select(o => o.Id).Order().ToArray();
        Assert.Equal(seed.Orders.Length - expected.Length, deleted);
        Assert.Equal(expected, await RemainingOrderIdsAsync(seed.Batch));
    }

    [Fact]
    public async Task ExecuteUpdate_joined_to_a_filtered_subquery_updates_the_matching_rows()
    {
        var seed = await SeedAsync("upd");
        await using var db = Fixture.Context();

        var updated = await db.WfxOrders.Where(o => o.Batch == seed.Batch)
            .Join(db.WfxCustomers.Where(c => c.IsBlocked), o => o.CustomerId, c => c.Id, (o, c) => o)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Total, o => o.Total + 10), Ct);

        var expected = seed.Orders.Select(o => (o.Id, Total: o.Customer!.IsBlocked ? o.Total + 10 : o.Total)).OrderBy(x => x.Id).ToArray();
        Assert.Equal(seed.Orders.Count(o => o.Customer!.IsBlocked), updated);
        var actual = (await db.WfxOrders.Where(o => o.Batch == seed.Batch).ToListAsync(Ct)).Select(o => (o.Id, o.Total)).OrderBy(x => x.Id).ToArray();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ExecuteDelete_joined_to_an_entity_with_a_global_filter_applies_the_filter()
    {
        var seed = await SeedAsync("flt");
        await using var db = Fixture.Filtered();

        var deleted = await db.WfxOrders.Where(o => o.Batch == seed.Batch)
            .Join(db.WfxCustomers.Where(c => c.IsBlocked), o => o.CustomerId, c => c.Id, (o, c) => o)
            .ExecuteDeleteAsync(Ct);

        var expected = seed.Orders.Where(o => !(o.Customer!.IsBlocked && !o.Customer.IsDeleted)).Select(o => o.Id).Order().ToArray();
        Assert.Equal(seed.Orders.Length - expected.Length, deleted);
        Assert.Equal(expected, await RemainingOrderIdsAsync(seed.Batch));
    }

    /// <summary>
    /// A value read through a required navigation to an entity with a global filter. Today the navigation is joined as
    /// a LEFT JOIN (review task Q-8), which ExecuteUpdate cannot combine with navigation values: the error must say so
    /// instead of blaming paging or DISTINCT. Once the navigation is an inner join the update must give the C# result.
    /// </summary>
    [Fact]
    public async Task ExecuteUpdate_with_a_value_from_a_filtered_navigation_works_or_names_the_real_reason()
    {
        var seed = await SeedAsync("nav");
        await using var db = Fixture.Filtered();
        int updated;
        try
        {
            updated = await db.WfxOrders.Where(o => o.Batch == seed.Batch).ExecuteUpdateAsync(s => s.SetProperty(o => o.Note, o => o.Customer!.Name), Ct);
        }
        catch (InvalidOperationException error)
        {
            Assert.Contains("outer or lateral join", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("paging", error.Message, StringComparison.Ordinal);
            return;
        }

        // C#: the filter hides deleted customers, so their orders are excluded (inner join semantics, as EF Core).
        var expected = seed.Orders.Select(o => (o.Id, Note: o.Customer!.IsDeleted ? null : o.Customer.Name)).OrderBy(x => x.Id).ToArray();
        Assert.Equal(seed.Orders.Count(o => !o.Customer!.IsDeleted), updated);
        await using var check = Fixture.Context();
        var actual = (await check.WfxOrders.Where(o => o.Batch == seed.Batch).ToListAsync(Ct)).Select(o => (o.Id, o.Note)).OrderBy(x => x.Id).ToArray();
        Assert.Equal(expected, actual);
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlSetBasedJoinTests(PostgreSqlWritesFixFixture fixture) : SetBasedJoinTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerSetBasedJoinTests(SqlServerWritesFixFixture fixture) : SetBasedJoinTests(fixture);
