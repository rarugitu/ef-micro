using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Rarugitu.EfMicro.IntegrationTests.Spec.Domain;

// Read-only shop domain used by the QRY and REL specs. Seed data: see SpecSchema (ids are noted there).

public enum OrderStatus
{
    Pending,
    Paid,
    Shipped,
    Cancelled,
}

/// <summary>Stored as its underlying number (MAP-9 default).</summary>
public enum CustomerTier
{
    Bronze = 0,
    Silver = 1,
    Gold = 2,
}

[Flags]
public enum Perks
{
    None = 0,
    FreeShipping = 1,
    Discount = 2,
    Priority = 4,
}

/// <summary>Positional record complex type, as in the PRD §7 walkthrough.</summary>
[ComplexType]
public record Address(string Street, string City, string Country);

public class Customer
{
    public int Id { get; set; }

    [MaxLength(100)]
    public required string Name { get; set; }

    public string? Email { get; set; }

    public int? Rating { get; set; }

    public CustomerTier Tier { get; set; }

    public Perks Perks { get; set; }

    public required Address Address { get; set; }

    public DateTimeOffset SignedUpAt { get; set; }

    public List<Order> Orders { get; set; } = [];

    public CustomerProfile? Profile { get; set; }
}

public class CustomerProfile
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public required string Bio { get; set; }
}

public class Order
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public Customer Customer { get; set; } = null!;

    public OrderStatus Status { get; set; }

    [Precision(18, 2)]
    public decimal Total { get; set; }

    public DateOnly PlacedOn { get; set; }

    public string? Note { get; set; }

    public int? ShipperId { get; set; }

    public Shipper? Shipper { get; set; }

    public List<OrderLine> Lines { get; set; } = [];
}

public class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public Order Order { get; set; } = null!;

    public int ProductId { get; set; }

    public Product Product { get; set; } = null!;

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }
}

/// <summary>Mapped to the table "Carriers" because the context's set property is named <c>Carriers</c> (MAP-1).</summary>
public class Shipper
{
    public int Id { get; set; }

    public required string Name { get; set; }
}

/// <summary>Has no set property on the context, so its table name is the type name "Category" (MAP-1).</summary>
public class Category
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public List<Product> Products { get; set; } = [];
}

public class Product
{
    public int Id { get; set; }

    public required string Sku { get; set; }

    public required string Name { get; set; }

    public decimal Price { get; set; }

    public int? CategoryId { get; set; }

    public Category? Category { get; set; }

    public List<ProductTag> ProductTags { get; set; } = [];
}

/// <summary>Key "TagId" by the <c>&lt;Type&gt;Id</c> convention (MAP-1).</summary>
public class Tag
{
    public int TagId { get; set; }

    public required string Name { get; set; }

    public List<ProductTag> ProductTags { get; set; } = [];
}

/// <summary>Explicit join entity for many-to-many (REL-7) with a composite key (MAP-7).</summary>
[PrimaryKey(nameof(ProductId), nameof(TagId))]
public class ProductTag
{
    public int ProductId { get; set; }

    public Product Product { get; set; } = null!;

    public int TagId { get; set; }

    public Tag Tag { get; set; } = null!;
}

/// <summary>Rows crafted for the C# null-semantics truth table (QRY-7).</summary>
public class NullPair
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public int? A { get; set; }

    public int? B { get; set; }

    public string? S { get; set; }

    public string? T { get; set; }

    public bool? F { get; set; }
}

/// <summary>Strings with LIKE wildcards, quotes, unicode, empty and null values (QRY-4).</summary>
public class TextRow
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public string? Value { get; set; }
}

public enum Priority
{
    Low = 0,
    Normal = 1,
    High = 2,
}

/// <summary>One property per supported CLR type (MAP-9).</summary>
public class TypeRow
{
    public int Id { get; set; }

    public required string Tag { get; set; }

    public int Int { get; set; }

    public long Long { get; set; }

    public short Short { get; set; }

    public byte Byte { get; set; }

    public double Double { get; set; }

    public float Float { get; set; }

    [Precision(18, 4)]
    public decimal Dec { get; set; }

    public bool Bool { get; set; }

    public char Char { get; set; }

    public Guid Guid { get; set; }

    public byte[] Bytes { get; set; } = [];

    public DateTime DateTime { get; set; }

    public DateTimeOffset Dto { get; set; }

    public DateOnly Date { get; set; }

    public TimeOnly Time { get; set; }

    public TimeSpan Span { get; set; }

    public Priority Priority { get; set; }

    public int? NInt { get; set; }

    [Precision(18, 4)]
    public decimal? NDec { get; set; }

    public DateOnly? NDate { get; set; }

    public Guid? NGuid { get; set; }

    public bool? NBool { get; set; }

    public Priority? NPriority { get; set; }
}

/// <summary>Self-referencing relationship configured with [ForeignKey] and [InverseProperty] (REL-1, MAP-2).</summary>
public class Employee
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public int? ManagerId { get; set; }

    [ForeignKey(nameof(ManagerId))]
    public Employee? Manager { get; set; }

    [InverseProperty(nameof(Manager))]
    public List<Employee> Reports { get; set; } = [];
}

/// <summary>Two relationships to the same principal type, disambiguated by [InverseProperty] (REL-1).</summary>
public class Airport
{
    public int Id { get; set; }

    [MaxLength(3)]
    public required string Code { get; set; }

    [InverseProperty(nameof(Flight.Origin))]
    public List<Flight> Departures { get; set; } = [];

    [InverseProperty(nameof(Flight.Destination))]
    public List<Flight> Arrivals { get; set; } = [];
}

public class Flight
{
    public int Id { get; set; }

    public required string Number { get; set; }

    public int OriginId { get; set; }

    [ForeignKey(nameof(OriginId))]
    public Airport Origin { get; set; } = null!;

    public int DestinationId { get; set; }

    [ForeignKey(nameof(DestinationId))]
    public Airport Destination { get; set; } = null!;
}

// Projection targets.
public record CustomerSummary(int Id, string Name, int OrderCount, decimal TotalSpent);

public record OrderSummary(int Id, string CustomerName, decimal Total);

public class OrderDto
{
    public int Id { get; set; }

    public OrderStatus Status { get; set; }

    public string? CustomerName { get; set; }
}

/// <summary>The shop context: sets as auto-properties and as <c>=&gt; Set&lt;T&gt;()</c> (CTX-1).</summary>
public sealed class ShopDb(MicroContextOptions<ShopDb> options) : MicroContext(options)
{
    public MicroSet<Customer> Customers { get; set; } = null!;

    public MicroSet<Order> Orders { get; init; } = null!;

    public MicroSet<OrderLine> OrderLines => Set<OrderLine>();

    public MicroSet<Product> Products => Set<Product>();

    public MicroSet<Shipper> Carriers { get; set; } = null!;

    public MicroSet<Tag> Tags { get; set; } = null!;

    public MicroSet<ProductTag> ProductTags { get; set; } = null!;

    public MicroSet<CustomerProfile> CustomerProfiles { get; set; } = null!;

    public MicroSet<NullPair> NullPairs { get; set; } = null!;

    public MicroSet<TextRow> TextRows { get; set; } = null!;

    public MicroSet<TypeRow> TypeRows { get; set; } = null!;

    public MicroSet<Employee> Employees { get; set; } = null!;

    public MicroSet<Airport> Airports { get; set; } = null!;

    public MicroSet<Flight> Flights { get; set; } = null!;

    // Category deliberately has no set property (MAP-1: table name falls back to the type name).

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>(order =>
        {
            order.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            order.HasOne(o => o.Shipper).WithMany().HasForeignKey(o => o.ShipperId);
        });

        modelBuilder.Entity<Customer>()
            .HasOne(c => c.Profile)
            .WithOne(p => p.Customer)
            .HasForeignKey<CustomerProfile>(p => p.CustomerId);
    }
}
