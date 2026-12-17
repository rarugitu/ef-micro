using Microsoft.Extensions.DependencyInjection;
using Rarugitu.EfMicro.AotSample.Model;

namespace Rarugitu.EfMicro.AotSample;

/// <summary>
/// The sample context: auto-property sets of every shape, initialized by generated code (CTX-1). It is created by hand
/// with a connection string (OnConfiguring) or by DI / for an external connection with ready-made options (CTX-2, TX-4).
/// </summary>
internal sealed class SampleContext : MicroContext
{
    public const string Schema = "aot_sample";
    public const string SoftDelete = "SoftDelete";
    public const string Tenant = "Tenant";

    private readonly string? _connectionString;

    public SampleContext(string connectionString) => _connectionString = connectionString;

    /// <summary>The DI constructor. IMicroContextFactory activates through ActivatorUtilities, which needs it marked when there are several constructors.</summary>
    [ActivatorUtilitiesConstructor]
    public SampleContext(MicroContextOptions<SampleContext> options)
        : base(options)
    {
    }

    /// <summary>The tenant of the <see cref="Tenant"/> filter, read per context instance (FLT-3).</summary>
    public int TenantId { get; set; } = 1;

    public MicroSet<Product> Products { get; init; } = null!;

    public MicroSet<Customer> Customers { get; private set; } = null!;

    public MicroSet<Order> Orders { get; set; } = null!;

    public MicroSet<OrderLine> OrderLines { get; set; } = null!;

    public MicroSet<Tag> Tags { get; } = null!;

    public MicroSet<Note> Notes => Set<Note>();

    public MicroSet<ProductTag> ProductTags { get; set; } = null!;

    public MicroSet<CustomerTotal> CustomerTotals { get; set; } = null!;

    public MicroSet<Folder> Folders { get; set; } = null!;

    public MicroSet<Document> Documents { get; set; } = null!;

    public MicroSet<Account> Accounts { get; set; } = null!;

    public MicroSet<Warehouse> Warehouses { get; set; } = null!;

    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            SampleDatabase.Use(optionsBuilder, _connectionString ?? throw new InvalidOperationException("No connection string or options."));
        }

        optionsBuilder.UseSnakeCaseNamingConvention();
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        => configurationBuilder.Properties<CustomerId>().HaveConversion<CustomerIdConverter>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<Customer>(customer =>
        {
            customer.Property(c => c.Id).ValueGeneratedOnAdd();

            // CON-1: the database-generated row version is PostgreSQL's xmin (uint) or a SQL Server rowversion (byte[]).
            if (SampleDatabase.IsSqlServer)
            {
                customer.Property(c => c.RowVersion).IsRowVersion();
                customer.Ignore(c => c.Version);
            }
            else
            {
                customer.Property(c => c.Version).IsRowVersion();
                customer.Ignore(c => c.RowVersion);
            }
        });
        modelBuilder.Entity<CustomerTotal>().ToView("customer_totals");
        modelBuilder.Entity<OrderLine>().Property(l => l.UnitPrice).HasPrecision(10, 2);
        modelBuilder.Entity<Document>(document =>
        {
            document.HasQueryFilter(SoftDelete, d => !d.IsDeleted);
            document.HasQueryFilter(Tenant, d => d.TenantId == TenantId, applyToWrites: true);
        });
        modelBuilder.Entity<Account>().Property(a => a.Balance).HasPrecision(12, 2);
        modelBuilder.Entity<Warehouse>().ComplexProperty(w => w.Site).ComplexProperty(s => s.Location);
    }
}
