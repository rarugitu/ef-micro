using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Rarugitu.EfMicro;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.AotSample.Model;

// Entity shapes exercised under NativeAOT: private setters, init and required members, records, backing fields,
// class and struct complex types, value converters, strongly typed ids, composite keys, keyless views.

public enum ProductStatus
{
    Draft,
    Active,
    Retired,
}

public sealed class Product
{
    public int Id { get; private set; }                       // identity read back through a private setter (MAP-6)

    [StringLength(100)]                                      // not [MaxLength]: its constructor is RequiresUnreferencedCode
    public required string Name { get; init; }               // required + init (MAP-5)

    public decimal Price { get; set; }

    public bool IsActive { get; set; }

    public ProductStatus Status { get; set; }                // stored as text (VAL-4, configured in ProductConfiguration)

    public Dimensions Size { get; set; }                     // struct complex type (VAL-1, configured in ProductConfiguration)
}

public struct Dimensions
{
    public int Width { get; set; }

    public int Height { get; set; }
}

/// <summary>A strongly typed key (VAL-5), stored as int.</summary>
public readonly record struct CustomerId(int Value);

public sealed class CustomerIdConverter() : ValueConverter<CustomerId, int>(id => id.Value, value => new CustomerId(value));

public class Customer
{
    public CustomerId Id { get; set; }

    public required string Name { get; set; }

    public Address Address { get; set; } = new("", "");

    public uint Version { get; private set; }                // PostgreSQL xmin row version (CON-1)

    public List<Order> Orders { get; set; } = [];
}

[ComplexType]
public sealed record Address(string Street, string City)     // record complex type bound through its constructor
{
    public string? PostCode { get; init; }
}

public class Order
{
    public int Id { get; set; }

    public CustomerId CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public decimal Total { get; set; }

    public DateTimeOffset PlacedAt { get; set; }
}

/// <summary>A positional record entity with a client-generated version 7 Guid key (MAP-5, MAP-10).</summary>
public sealed record Tag(Guid Id, string Label);

/// <summary>Get-only properties set through their backing fields; a private constructor for materialization.</summary>
public sealed class Note
{
    private Note()
    {
    }

    public Note(string text) => Text = text;

    public int Id { get; }

    public string Text { get; } = "";
}

[PrimaryKey(nameof(ProductId), nameof(TagId))]
public sealed class ProductTag
{
    public int ProductId { get; set; }

    public Guid TagId { get; set; }
}

/// <summary>A keyless type mapped to a view (MAP-8).</summary>
[Keyless]
public sealed class CustomerTotal
{
    public CustomerId CustomerId { get; set; }

    public long OrderCount { get; set; }

    public decimal TotalSpent { get; set; }
}

/// <summary>Discovered by the source generator: no assembly scanning (MAP-3).</summary>
internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("catalog_products");
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.Price).HasPrecision(10, 2);
        builder.ComplexProperty(p => p.Size);
    }
}
