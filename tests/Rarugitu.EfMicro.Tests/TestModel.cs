using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Rarugitu.EfMicro.Tests;

public enum OrderStatus
{
    Pending,
    Paid,
    Shipped,
}

public class Customer
{
    public int Id { get; set; }

    [MaxLength(100)]
    public required string Name { get; set; }

    public string? Email { get; set; }

    public Address Address { get; set; } = new();

    public List<Order> Orders { get; set; } = [];
}

[ComplexType]
public class Address
{
    public string City { get; set; } = "";

    public string? PostCode { get; set; }
}

public class Order
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public OrderStatus Status { get; set; }

    public decimal Total { get; set; }

    public DateTime CreatedAt { get; set; }

    public bool IsPriority { get; set; }

    public int? ShippingDays { get; set; }
}

public class Product
{
    public int ProductId { get; set; }

    [Column("product_name")]
    public string Name { get; set; } = "";

    [Precision(10, 3)]
    public decimal Price { get; set; }

    public bool IsActive { get; set; }

    public string? Category { get; set; }
}

public class Payment
{
    public Guid Id { get; set; }

    public decimal Amount { get; set; }
}

[PrimaryKey(nameof(ProductId), nameof(Tag))]
public class ProductTag
{
    public int ProductId { get; set; }

    public string Tag { get; set; } = "";
}

[Keyless]
public class SalesSummary
{
    public string CustomerName { get; set; } = "";

    public decimal Total { get; set; }
}

public record Invoice(int Id, string Number, decimal Amount);

public class ShopContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<Customer> Customers { get; set; } = null!;

    public MicroSet<Order> Orders { get; set; } = null!;

    public MicroSet<Product> Products { get; init; } = null!;

    public MicroSet<Payment> Payments => Set<Payment>();

    public MicroSet<ProductTag> ProductTags { get; set; } = null!;

    public MicroSet<Invoice> Invoices { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>().Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
        modelBuilder.Entity<SalesSummary>().ToView("sales_summary");
    }
}

/// <summary>Builds contexts for SQL generation tests; no database is contacted.</summary>
public static class Contexts
{
    public static ShopContext SqlServer() => new(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

    public static ShopContext Npgsql() => new(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);

    public static ShopContext NpgsqlSnakeCase() => new(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").UseSnakeCaseNamingConvention().Options);
}
