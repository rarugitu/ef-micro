using Rarugitu.EfMicro.AotSample.Model;

namespace Rarugitu.EfMicro.AotSample;

/// <summary>The sample context: auto-property sets of every shape, initialized by generated code (CTX-1).</summary>
internal sealed class SampleContext(string connectionString) : MicroContext
{
    public const string Schema = "aot_sample";

    public MicroSet<Product> Products { get; init; } = null!;

    public MicroSet<Customer> Customers { get; private set; } = null!;

    public MicroSet<Order> Orders { get; set; } = null!;

    public MicroSet<Tag> Tags { get; } = null!;

    public MicroSet<Note> Notes => Set<Note>();

    public MicroSet<ProductTag> ProductTags { get; set; } = null!;

    public MicroSet<CustomerTotal> CustomerTotals { get; set; } = null!;

    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        => configurationBuilder.Properties<CustomerId>().HaveConversion<CustomerIdConverter>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Customer>(customer =>
        {
            customer.Property(c => c.Id).ValueGeneratedOnAdd();
            customer.Property(c => c.Version).IsRowVersion();
        });
        modelBuilder.Entity<CustomerTotal>().ToView("customer_totals");
    }
}
