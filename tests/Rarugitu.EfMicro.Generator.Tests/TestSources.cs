namespace Rarugitu.EfMicro.Generator.Tests;

/// <summary>Model sources compiled by the tests.</summary>
internal static class TestSources
{
    /// <summary>Entity shapes the generator must handle (MAP-5, MAP-6, VAL-1).</summary>
    public const string Domain = """
        using System.Collections.Generic;
        using System.ComponentModel.DataAnnotations.Schema;

        namespace Shop.Domain
        {
            public class Customer
            {
                public int Id { get; private set; }

                public required string Name { get; init; }

                public string? Email { get; set; }

                public Address Address { get; set; } = new("", "");

                public List<Order> Orders { get; set; } = [];

                public void AssignId(int id) => Id = id;
            }

            [ComplexType]
            public sealed record Address(string Street, string City)
            {
                public string? PostCode { get; init; }
            }

            public class Order
            {
                public int Id { get; set; }

                public int CustomerId { get; set; }

                public Customer? Customer { get; set; }

                public decimal Total { get; private set; }

                public Dimensions Size { get; set; }

                public HashSet<OrderLine> Lines { get; set; } = [];

                public void SetTotal(decimal total) => Total = total;
            }

            public class OrderLine
            {
                public int Id { get; set; }

                public int OrderId { get; set; }

                public string Sku => _sku;

                private string _sku = "";

                public OrderLine WithSku(string sku)
                {
                    _sku = sku;
                    return this;
                }
            }

            public struct Dimensions
            {
                public int Width { get; set; }

                public int Height { get; set; }
            }

            public sealed record Tag(int Id, string Label);

            public class Note
            {
                private Note()
                {
                }

                public Note(int id, string text)
                {
                    Id = id;
                    Text = text;
                }

                public int Id { get; }

                public string Text { get; } = "";
            }

            public static class Catalog
            {
                public class Product
                {
                    public int Id { get; set; }

                    public string Name { get; set; } = "";

                    public Product[] Related { get; set; } = [];

                    public int? ProductId { get; set; }
                }
            }
        }
        """;

    /// <summary>Two contexts with different set shapes and a configuration class.</summary>
    public const string Contexts = """
        using Rarugitu.EfMicro;
        using Shop.Domain;

        namespace Shop.Data
        {
            public abstract class ContextBase : MicroContext
            {
                public MicroSet<Customer> Customers { get; init; } = null!;
            }

            public sealed class ShopDb : ContextBase
            {
                public MicroSet<Order> Orders { get; private set; } = null!;

                public MicroSet<OrderLine> Lines { get; } = null!;

                public MicroSet<Tag> Tags => Set<Tag>();

                public MicroSet<Note> Notes { get; set; } = null!;

                internal MicroSet<Catalog.Product> Products { get; set; } = null!;

                protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");

                protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Order>().ComplexProperty(o => o.Size);
            }

            public sealed class AuditDb : MicroContext
            {
                public MicroSet<Tag> Tags { get; set; } = null!;

                protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
            }

            internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
            {
                public void Configure(EntityTypeBuilder<Customer> builder) => builder.ToTable("clients");
            }

            internal sealed class NoteConfiguration : IEntityTypeConfiguration<Note>
            {
                private NoteConfiguration()
                {
                }

                public void Configure(EntityTypeBuilder<Note> builder) => builder.ToTable("notes", "audit");
            }
        }
        """;
}
