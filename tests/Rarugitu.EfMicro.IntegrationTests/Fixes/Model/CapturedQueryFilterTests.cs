namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>
/// S-1 (FLT-3, FLT-5): a query filter that uses a query captured in <c>OnModelCreating</c>
/// (<c>allowed.Contains(o.TenantId)</c>) runs that query as a subquery with the executing context's values, for reads,
/// <c>UpdateAsync</c> and <c>ExecuteDeleteAsync</c>; it never runs on (or needs) the context that built the model.
/// </summary>
public abstract class CapturedQueryFilterTests(ModelFixture fixture)
{
    private static int _next = Random.Shared.Next(1_000_000, 2_000_000) * 4;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MfMembershipDb Create(int userId) => new(fixture.Options<MfMembershipDb>()) { UserId = userId };

    /// <summary>Two users, each a member of one tenant; tenant A has two orders, tenant B one.</summary>
    private async Task<(string Marker, int UserA, int UserB, int TenantA, int TenantB)> ArrangeAsync()
    {
        var first = Interlocked.Add(ref _next, 4);
        var (userA, userB, tenantA, tenantB) = (first, first + 1, first + 2, first + 3);
        var marker = "cq-" + Guid.NewGuid().ToString("N")[..10];
        await fixture.ExecuteAsync(
            $"INSERT INTO {fixture.Q("mf_memberships")} ({fixture.Q("UserId")}, {fixture.Q("TenantId")}) VALUES ({userA}, {tenantA}), ({userB}, {tenantB})",
            Ct);
        await fixture.ExecuteAsync(
            $"INSERT INTO {fixture.Q("mf_tenant_orders")} ({fixture.Q("TenantId")}, {fixture.Q("Name")}) VALUES ({tenantA}, '{marker}-a1'), ({tenantA}, '{marker}-a2'), ({tenantB}, '{marker}-b1')",
            Ct);
        return (marker, userA, userB, tenantA, tenantB);
    }

    private async Task<long> CountAsync(string marker, int tenantId)
        => Convert.ToInt64(await fixture.ScalarAsync(
            $"SELECT COUNT(*) FROM {fixture.Q("mf_tenant_orders")} WHERE {fixture.Q("TenantId")} = {tenantId} AND {fixture.Q("Name")} LIKE '{marker}%'",
            Ct));

    [Fact]
    public async Task Each_context_instance_reads_the_tenants_of_its_own_user()
    {
        var (marker, userA, userB, _, _) = await ArrangeAsync();
        await using var a = Create(userA);
        await using var b = Create(userB);

        var aNames = await a.Orders.Where(o => o.Name.StartsWith(marker)).Select(o => o.Name).ToListAsync(Ct);
        var bNames = await b.Orders.Where(o => o.Name.StartsWith(marker)).Select(o => o.Name).ToListAsync(Ct);

        Assert.Equal([$"{marker}-a1", $"{marker}-a2"], aNames.Order());
        Assert.Equal([$"{marker}-b1"], bNames);
        Assert.Equal(1, await b.Orders.CountAsync(o => o.Name.StartsWith(marker), Ct));
    }

    [Fact]
    public async Task Queries_work_after_the_context_that_built_the_model_is_disposed()
    {
        var (marker, userA, userB, _, _) = await ArrangeAsync();
        await using (var a = Create(userA))
        {
            Assert.Equal(2, await a.Orders.CountAsync(o => o.Name.StartsWith(marker), Ct));
        }

        await using var b = Create(userB);
        Assert.Equal([$"{marker}-b1"], await b.Orders.Where(o => o.Name.StartsWith(marker)).Select(o => o.Name).ToListAsync(Ct));
    }

    [Fact]
    public async Task UpdateAsync_of_a_row_of_another_users_tenant_is_rejected()
    {
        var (marker, userA, userB, _, _) = await ArrangeAsync();
        await using var a = Create(userA);
        await using var b = Create(userB);
        var row = await a.Orders.SingleAsync(o => o.Name == marker + "-a1", Ct);

        row.Name = marker + "-stolen";
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => b.Orders.UpdateAsync(row, Ct));
        Assert.Equal(0L, Convert.ToInt64(await fixture.ScalarAsync($"SELECT COUNT(*) FROM {fixture.Q("mf_tenant_orders")} WHERE {fixture.Q("Name")} = '{marker}-stolen'", Ct)));

        row.Name = marker + "-a1-renamed";
        await a.Orders.UpdateAsync(row, Ct);
        Assert.Equal(1L, Convert.ToInt64(await fixture.ScalarAsync($"SELECT COUNT(*) FROM {fixture.Q("mf_tenant_orders")} WHERE {fixture.Q("Name")} = '{marker}-a1-renamed'", Ct)));
    }

    [Fact]
    public async Task ExecuteDeleteAsync_deletes_only_the_rows_of_the_executing_users_tenants()
    {
        var (marker, userA, userB, tenantA, tenantB) = await ArrangeAsync();
        await using var a = Create(userA);
        _ = await a.Orders.CountAsync(Ct);
        await using var b = Create(userB);

        var deleted = await b.Orders.Where(o => o.Name.StartsWith(marker)).ExecuteDeleteAsync(Ct);

        Assert.Equal(1, deleted);
        Assert.Equal(2L, await CountAsync(marker, tenantA));
        Assert.Equal(0L, await CountAsync(marker, tenantB));
    }
}

[Collection(PostgreSqlModelCollection.Name)]
public sealed class PostgreSqlCapturedQueryFilterTests(PostgreSqlModelFixture fixture) : CapturedQueryFilterTests(fixture);

[Collection(SqlServerModelCollection.Name)]
public sealed class SqlServerCapturedQueryFilterTests(SqlServerModelFixture fixture) : CapturedQueryFilterTests(fixture);

public class MfMembership
{
    public int Id { get; set; }

    public int UserId { get; set; }

    public int TenantId { get; set; }
}

public sealed class MfMembershipDb(MicroContextOptions<MfMembershipDb> options) : MicroContext(options)
{
    public int UserId { get; set; }

    public MicroSet<MfTenantOrder> Orders { get; set; } = null!;

    public MicroSet<MfMembership> Memberships { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MfMembership>().ToTable("mf_memberships");
        var allowed = Memberships.Where(m => m.UserId == UserId).Select(m => m.TenantId);
        modelBuilder.Entity<MfTenantOrder>(order =>
        {
            order.ToTable("mf_tenant_orders");
            order.HasQueryFilter("Member", o => allowed.Contains(o.TenantId), applyToWrites: true);
        });
    }
}
