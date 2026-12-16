namespace Rarugitu.EfMicro.IntegrationTests.Infrastructure;

public enum ProviderKind
{
    PostgreSql,
    SqlServer,
}

/// <summary>The shared test context. The model is built once per provider (the provider is part of the cache key).</summary>
public sealed class ShopContext(MicroContextOptions options, ProviderKind provider, Guid tenantId) : MicroContext(options)
{
    public MicroSet<Customer> Customers { get; set; } = null!;

    public MicroSet<Order> Orders { get; set; } = null!;

    public MicroSet<OrderLine> OrderLines { get; set; } = null!;

    public MicroSet<Product> Products { get; set; } = null!;

    public MicroSet<ProductTag> ProductTags { get; set; } = null!;

    public MicroSet<CustomerOrderSummary> CustomerOrderSummaries { get; set; } = null!;

    public MicroSet<Payment> Payments { get; set; } = null!;

    public ProviderKind Provider { get; } = provider;

    /// <summary>The tenant used by the Tenant query filter (FLT-3: rebound per context instance).</summary>
    public Guid TenantId { get; } = tenantId;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        => configurationBuilder.Properties<CustomerId>().HaveConversion<CustomerIdConverter>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(customer =>
        {
            customer.Property(c => c.Id).ValueGeneratedOnAdd();
            customer.HasQueryFilter("Tenant", c => c.TenantId == TenantId, applyToWrites: true);
        });

        modelBuilder.Entity<Order>(order =>
        {
            order.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            order.HasQueryFilter("SoftDelete", o => !o.IsDeleted);
            order.HasQueryFilter("Tenant", o => o.TenantId == TenantId, applyToWrites: true);
            if (Provider == ProviderKind.SqlServer)
            {
                order.Property(o => o.RowVersion).IsRowVersion();
                order.Ignore(o => o.Xmin);
            }
            else
            {
                order.Property(o => o.Xmin).IsRowVersion();
                order.Ignore(o => o.RowVersion);
            }
        });

        modelBuilder.Entity<CustomerOrderSummary>().HasNoKey().ToView("CustomerOrderSummaries");
    }
}
