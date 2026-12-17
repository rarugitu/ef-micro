namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>
/// S-1 (FLT-3, FLT-5): a tenant filter written in a configuration class or a static helper reads each context
/// instance's tenant, for queries, <c>UpdateAsync</c> and <c>ExecuteDeleteAsync</c>.
/// </summary>
public abstract class QueryFilterIsolationTests(ModelFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Shapes => ["configuration", "helper"];

    private MfTenantDb Create(string shape, int tenantId)
        => shape == "configuration"
            ? new MfConfigTenantDb(fixture.Options<MfConfigTenantDb>()) { TenantId = tenantId }
            : new MfHelperTenantDb(fixture.Options<MfHelperTenantDb>()) { TenantId = tenantId };

    private async Task<string> ArrangeAsync(string shape)
    {
        var marker = shape + "-" + Guid.NewGuid().ToString("N")[..10];
        var table = fixture.Q("mf_tenant_orders");
        await fixture.ExecuteAsync(
            $"INSERT INTO {table} ({fixture.Q("TenantId")}, {fixture.Q("Name")}) VALUES (1, '{marker}-t1-a'), (1, '{marker}-t1-b'), (2, '{marker}-t2-a')",
            Ct);
        return marker;
    }

    private Task<object?> CountAsync(string marker, int tenantId)
        => fixture.ScalarAsync(
            $"SELECT COUNT(*) FROM {fixture.Q("mf_tenant_orders")} WHERE {fixture.Q("TenantId")} = {tenantId} AND {fixture.Q("Name")} LIKE '{marker}%'",
            Ct);

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task Each_context_instance_reads_its_own_tenant(string shape)
    {
        var marker = await ArrangeAsync(shape);
        await using var first = Create(shape, 1);
        await using var second = Create(shape, 2);

        var firstNames = await first.Orders.Where(o => o.Name.StartsWith(marker)).Select(o => o.Name).ToListAsync(Ct);
        var secondNames = await second.Orders.Where(o => o.Name.StartsWith(marker)).Select(o => o.Name).ToListAsync(Ct);

        Assert.Equal([$"{marker}-t1-a", $"{marker}-t1-b"], firstNames.Order());
        Assert.Equal([$"{marker}-t2-a"], secondNames);
        Assert.Equal(2, await first.Orders.CountAsync(o => o.Name.StartsWith(marker), Ct));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task UpdateAsync_of_another_tenants_row_is_rejected(string shape)
    {
        var marker = await ArrangeAsync(shape);
        await using var first = Create(shape, 1);
        await using var second = Create(shape, 2);
        var row = await first.Orders.SingleAsync(o => o.Name == marker + "-t1-a", Ct);

        row.Name = marker + "-stolen";
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => second.Orders.UpdateAsync(row, Ct));
        Assert.Equal(1L, Convert.ToInt64(await fixture.ScalarAsync($"SELECT COUNT(*) FROM {fixture.Q("mf_tenant_orders")} WHERE {fixture.Q("Name")} = '{marker}-t1-a'", Ct)));

        row.Name = marker + "-t1-renamed";
        await first.Orders.UpdateAsync(row, Ct);
        Assert.Equal(1L, Convert.ToInt64(await fixture.ScalarAsync($"SELECT COUNT(*) FROM {fixture.Q("mf_tenant_orders")} WHERE {fixture.Q("Name")} = '{marker}-t1-renamed'", Ct)));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task ExecuteDeleteAsync_deletes_only_the_executing_tenants_rows(string shape)
    {
        var marker = await ArrangeAsync(shape);
        await using var first = Create(shape, 1);
        _ = await first.Orders.CountAsync(Ct); // the first instance builds the model
        await using var second = Create(shape, 2);

        var deleted = await second.Orders.Where(o => o.Name.StartsWith(marker)).ExecuteDeleteAsync(Ct);

        Assert.Equal(1, deleted);
        Assert.Equal(2L, Convert.ToInt64(await CountAsync(marker, 1)));
        Assert.Equal(0L, Convert.ToInt64(await CountAsync(marker, 2)));
    }
}

[Collection(PostgreSqlModelCollection.Name)]
public sealed class PostgreSqlQueryFilterIsolationTests(PostgreSqlModelFixture fixture) : QueryFilterIsolationTests(fixture);

[Collection(SqlServerModelCollection.Name)]
public sealed class SqlServerQueryFilterIsolationTests(SqlServerModelFixture fixture) : QueryFilterIsolationTests(fixture);

public class MfTenantOrder
{
    public int Id { get; set; }

    public int TenantId { get; set; }

    public required string Name { get; set; }
}

public abstract class MfTenantDb(MicroContextOptions options) : MicroContext(options)
{
    public int TenantId { get; set; }

    public MicroSet<MfTenantOrder> Orders { get; set; } = null!;
}

internal sealed class MfTenantOrderConfiguration(MfTenantDb db) : IEntityTypeConfiguration<MfTenantOrder>
{
    public void Configure(EntityTypeBuilder<MfTenantOrder> builder)
    {
        builder.ToTable("mf_tenant_orders");
        builder.HasQueryFilter("Tenant", o => o.TenantId == db.TenantId, applyToWrites: true);
    }
}

internal static class MfTenantFilters
{
    public static void Apply(ModelBuilder modelBuilder, MfTenantDb db)
        => modelBuilder.Entity<MfTenantOrder>(order =>
        {
            order.ToTable("mf_tenant_orders");
            order.HasQueryFilter("Tenant", o => o.TenantId == db.TenantId, applyToWrites: true);
        });
}

public sealed class MfConfigTenantDb(MicroContextOptions<MfConfigTenantDb> options) : MfTenantDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new MfTenantOrderConfiguration(this));
}

public sealed class MfHelperTenantDb(MicroContextOptions<MfHelperTenantDb> options) : MfTenantDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => MfTenantFilters.Apply(modelBuilder, this);
}
