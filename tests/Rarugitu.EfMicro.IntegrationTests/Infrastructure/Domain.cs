using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.IntegrationTests.Infrastructure;

/// <summary>A strongly typed key (stored as int via <see cref="CustomerIdConverter"/>).</summary>
public readonly record struct CustomerId(int Value);

public sealed class CustomerIdConverter() : ValueConverter<CustomerId, int>(id => id.Value, value => new CustomerId(value));

public enum OrderStatus
{
    Pending,
    Paid,
    Shipped,
    Cancelled,
}

public class Customer
{
    public CustomerId Id { get; set; }

    [MaxLength(100)]
    public required string Name { get; set; }

    public string? Email { get; set; }

    public Address Address { get; set; } = new();

    public Guid TenantId { get; set; }

    public List<Order> Orders { get; set; } = [];
}

[ComplexType]
public record Address
{
    public string Street { get; init; } = "";

    public string City { get; init; } = "";

    public string? PostCode { get; init; }
}

public class Order
{
    public int Id { get; set; }

    public CustomerId CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public OrderStatus Status { get; set; }

    public decimal Total { get; set; }

    public bool IsDeleted { get; set; }

    public Guid TenantId { get; set; }

    /// <summary>Stored as UTC (timestamptz on PostgreSQL).</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>SQL Server row version (ignored on PostgreSQL).</summary>
    public byte[]? RowVersion { get; set; }

    /// <summary>PostgreSQL row version, the xmin system column (ignored on SQL Server).</summary>
    public uint Xmin { get; set; }

    public List<OrderLine> Lines { get; set; } = [];
}

public class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public Order? Order { get; set; }

    public int ProductId { get; set; }

    public Product? Product { get; set; }

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }
}

public class Product
{
    public int Id { get; set; }

    [MaxLength(50)]
    public required string Sku { get; set; }

    public required string Name { get; set; }

    [Precision(18, 2)]
    public decimal Price { get; set; }

    public bool IsActive { get; set; }

    public string? Category { get; set; }

    /// <summary>Application-managed version counter (CON-2).</summary>
    [ConcurrencyCheck]
    public int Version { get; set; }
}

[PrimaryKey(nameof(ProductId), nameof(Tag))]
public class ProductTag
{
    public int ProductId { get; set; }

    [MaxLength(50)]
    public required string Tag { get; set; }
}

/// <summary>Keyless type mapped to a view (MAP-8).</summary>
public class CustomerOrderSummary
{
    public CustomerId CustomerId { get; set; }

    public string CustomerName { get; set; } = "";

    public int OrderCount { get; set; }

    public decimal TotalSpent { get; set; }
}

/// <summary>Guid key generated on the client: version 7 on PostgreSQL, SQL Server-ordered on SQL Server (MAP-10).</summary>
public class Payment
{
    public Guid Id { get; set; }

    public int OrderId { get; set; }

    public decimal Amount { get; set; }

    public DateTime PaidAt { get; set; }
}
