using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Rarugitu.EfMicro.IntegrationTests.Spec.Domain;

// Mapping shapes (MAP): records, non-public setters, attributes, configuration classes, keyless types, naming conventions.

/// <summary>A positional record entity: constructor binding for every column (MAP-5).</summary>
public record City(int Id, string Name, int Population);

/// <summary>Parameterized constructor, private setters, init-only and required members (MAP-5, MAP-6).</summary>
public class Account
{
    public Account(string owner, decimal balance)
    {
        Owner = owner;
        Balance = balance;
    }

    public int Id { get; private set; }

    public string Owner { get; private set; }

    [Precision(18, 2)]
    public decimal Balance { get; private set; }

    public required string Iban { get; init; }

    public string? Nickname { get; init; }

    public void Deposit(decimal amount) => Balance += amount;
}

/// <summary>DataAnnotations: [Table], [Key], [Column], [DatabaseGenerated(None)], [NotMapped], [MaxLength], [Required] (MAP-2).</summary>
[Table("legacy_widgets")]
public class LegacyWidget
{
    [Key]
    [Column("widget_no")]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Number { get; set; }

    [Column("label")]
    [Required]
    public string Label { get; set; } = "";

    [MaxLength(20)]
    public string Code { get; set; } = "";

    [NotMapped]
    public string Display => $"{Number}:{Label}";

    [NotMapped]
    public string? Scratch { get; set; }
}

/// <summary>Configured only by <see cref="PlanetConfiguration"/>, which nothing applies by hand (MAP-3 discovery).</summary>
public class Planet
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

public sealed class PlanetConfiguration : IEntityTypeConfiguration<Planet>
{
    public void Configure(EntityTypeBuilder<Planet> builder)
    {
        builder.ToTable("celestial_bodies");
        builder.Property(p => p.Id).HasColumnName("body_id").ValueGeneratedNever();
        builder.Property(p => p.Name).HasColumnName("body_name");
    }
}

/// <summary>Configured by <see cref="InvoiceConfiguration"/> applied with ApplyConfiguration (MAP-3).</summary>
public class Invoice
{
    public string InvoiceNo { get; set; } = "";

    public long AmountCents { get; set; }

    public DateOnly IssuedOn { get; set; }
}

public sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> builder)
    {
        builder.ToTable("invoice_headers");
        builder.HasKey(i => i.InvoiceNo);
        builder.Property(i => i.InvoiceNo).HasMaxLength(20);
        builder.Property(i => i.AmountCents).HasColumnName("amount_cents");
    }
}

/// <summary>Keyless type mapped to a view (MAP-8).</summary>
[Keyless]
public class ProductSale
{
    public int ProductId { get; set; }

    public string ProductName { get; set; } = "";

    public int UnitsSold { get; set; }
}

/// <summary>Keyless type mapped to a table with HasNoKey (MAP-8). Rows are written by a database trigger (WRT-7).</summary>
public class TriggerAudit
{
    public int RowId { get; set; }

    public string Action { get; set; } = "";
}

public sealed class MappingDb(MicroContextOptions<MappingDb> options) : MicroContext(options)
{
    public MicroSet<City> Cities { get; set; } = null!;

    public MicroSet<Account> Accounts { get; set; } = null!;

    public MicroSet<LegacyWidget> Widgets { get; set; } = null!;

    public MicroSet<Planet> Planets { get; set; } = null!;

    public MicroSet<Invoice> Invoices { get; set; } = null!;

    public MicroSet<ProductSale> ProductSales { get; set; } = null!;

    public MicroSet<TriggerAudit> TriggerAudits { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new InvoiceConfiguration());
        modelBuilder.Entity<ProductSale>().ToView("ProductSales");
        modelBuilder.Entity<TriggerAudit>().HasNoKey().ToTable("TriggerAudits");
    }
}

// ------------------------------------------------------------------ [Timestamp] (MAP-2, CON-1)

/// <summary>SQL Server: [Timestamp] on byte[] is a rowversion column.</summary>
[Table("StampedNotes")]
public class StampedNote
{
    public int Id { get; set; }

    public required string Text { get; set; }

    [Timestamp]
    public byte[]? RowVersion { get; set; }
}

public sealed class SqlStampDb(MicroContextOptions<SqlStampDb> options) : MicroContext(options)
{
    public MicroSet<StampedNote> Notes { get; set; } = null!;
}

/// <summary>PostgreSQL: [Timestamp] on uint is the xmin system column.</summary>
[Table("StampedNotes")]
public class XminNote
{
    public int Id { get; set; }

    public required string Text { get; set; }

    [Timestamp]
    public uint Version { get; set; }
}

public sealed class PgStampDb(MicroContextOptions<PgStampDb> options) : MicroContext(options)
{
    public MicroSet<XminNote> Notes { get; set; } = null!;
}

// ------------------------------------------------------------------ naming conventions (MAP-4)

[ComplexType]
public record PostMeta(string Slug, int WordCount);

public class BlogPost
{
    public int Id { get; set; }

    public required string BlogTitle { get; set; }

    public DateTime? PublishedOn { get; set; }

    public required string AuthorName { get; set; }

    public int ViewCount { get; set; }

    public required PostMeta Meta { get; set; }

    public List<BlogComment> Comments { get; set; } = [];
}

public class BlogComment
{
    public int Id { get; set; }

    public int BlogPostId { get; set; }

    public BlogPost? BlogPost { get; set; }

    public required string CommentText { get; set; }
}

/// <summary>snake_case: tables blog_posts/blog_comments, columns blog_title, meta_word_count, blog_post_id, ...</summary>
public sealed class SnakeDb(MicroContextOptions<SnakeDb> options) : MicroContext(options)
{
    public MicroSet<BlogPost> BlogPosts { get; set; } = null!;

    public MicroSet<BlogComment> BlogComments { get; set; } = null!;
}

public class LowerThing
{
    public int Id { get; set; }

    public required string DisplayName { get; set; }

    public int SortOrder { get; set; }
}

/// <summary>lowercase: table lowerthings, columns id, displayname, sortorder.</summary>
public sealed class LowerDb(MicroContextOptions<LowerDb> options) : MicroContext(options)
{
    public MicroSet<LowerThing> LowerThings { get; set; } = null!;
}

/// <summary>A context configured only in OnConfiguring (CTX-2: no DI, no options passed in).</summary>
public sealed class ConfiguringDb(Action<MicroContextOptionsBuilder> configure) : MicroContext
{
    public MicroSet<City> Cities { get; set; } = null!;

    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => configure(optionsBuilder);
}

/// <summary>A context whose options come in through the constructor, and OnConfiguring adds the naming convention.</summary>
public sealed class SnakeViaOnConfiguringDb(MicroContextOptions<SnakeViaOnConfiguringDb> options) : MicroContext(options)
{
    public MicroSet<BlogPost> BlogPosts { get; set; } = null!;

    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseSnakeCaseNamingConvention();
}
