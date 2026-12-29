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

    public List<ProductTag> Tags { get; set; } = [];         // many-to-many through the ProductTag join entity (REL-7)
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

    public uint Version { get; private set; }                // PostgreSQL xmin row version (CON-1); ignored on SQL Server

    public byte[]? RowVersion { get; private set; }          // SQL Server rowversion (CON-1); ignored on PostgreSQL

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

    public List<OrderLine> Lines { get; set; } = [];
}

/// <summary>The second collection level (Customer.Orders.Lines) for ThenInclude, split queries and REL-5.</summary>
public sealed class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public Order? Order { get; set; }

    public required string Sku { get; set; }

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }
}

/// <summary>A positional record entity with a client-generated Guid key (MAP-5, MAP-10).</summary>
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

    public Product? Product { get; set; }

    public Guid TagId { get; set; }

    public Tag? Tag { get; set; }
}

/// <summary>A keyless type mapped to a view (MAP-8).</summary>
[Keyless]
public sealed class CustomerTotal
{
    public CustomerId CustomerId { get; set; }

    public long OrderCount { get; set; }

    public decimal TotalSpent { get; set; }
}

[Flags]
public enum DocumentFlags
{
    None = 0,
    Pinned = 1,
    Shared = 2,
}

/// <summary>The principal of <see cref="Document"/>: its Include and navigations apply the documents' filters (FLT-2).</summary>
public sealed class Folder
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public List<Document> Documents { get; set; } = [];
}

/// <summary>Has two named query filters: "SoftDelete" and "Tenant" (a context member, applied to writes) (FLT-1..FLT-5).</summary>
public sealed class Document
{
    public int Id { get; set; }

    public int FolderId { get; set; }

    public Folder? Folder { get; set; }

    public required string Title { get; set; }

    public bool IsDeleted { get; set; }

    public int TenantId { get; set; }

    public DocumentFlags Flags { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>An application-managed version counter (CON-2).</summary>
public sealed class Account
{
    public int Id { get; set; }

    public required string Owner { get; set; }

    public decimal Balance { get; set; }

    [ConcurrencyCheck]
    public int Version { get; set; }
}

/// <summary>A struct complex type nested inside <see cref="Site"/> (VAL-1), configured fluently.</summary>
public record struct GeoPoint(double Lat, double Lng);

/// <summary>A complex type with a nested complex type: columns site_city, site_location_lat, site_location_lng.</summary>
[ComplexType]
public sealed record Site(string City, GeoPoint Location);

/// <summary>An optional complex type (VAL-2): all columns NULL means no manager.</summary>
[ComplexType]
public sealed record Contact(string Name, string Phone);

public sealed class Warehouse
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public required Site Site { get; set; }

    public Contact? Manager { get; set; }

    public DateOnly OpenedOn { get; set; }
}

/// <summary>Projection targets (QRY-2): a positional record (constructor) and a class (member init).</summary>
public sealed record CustomerSummary(CustomerId Id, string Name, int OrderCount, decimal Spent);

public sealed class OrderRow
{
    public int Id { get; set; }

    public string Customer { get; set; } = "";

    public decimal Total { get; set; }
}

/// <summary>Positional records that queries construct and read again: inherited, overridden and generic members.</summary>
public record PricedProduct(int Id, string Name, decimal Price);

public sealed record RankedProduct(int Id, string Name, decimal Price, int Rank) : PricedProduct(Id, Name, Price);

public abstract record NamedRow
{
    public abstract string Name { get; init; }
}

public sealed record OverridingRow(int Id, string Name) : NamedRow;

public readonly record struct Keyed<TKey>(TKey Key, string Name);

/// <summary>Not readable in SQL: a record that changes its argument, and a class with a constructor.</summary>
public sealed record TrimmedRecord(int Id, string Name)
{
    public string Name { get; init; } = Name.Trim();
}

public sealed class TrimmedClass(int id, string name)
{
    public int Id { get; } = id;

    public string Name { get; } = name.Trim();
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
