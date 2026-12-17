using System.ComponentModel.DataAnnotations.Schema;

namespace Rarugitu.EfMicro.Tests.Fixes.Qexpr;

// A model for the expression-translation fixes (qexpr area): SQL text is asserted without a database.

public enum QxuTier
{
    Bronze,
    Silver,
    Gold,
}

[Flags]
public enum QxuFlags
{
    None = 0,
    Red = 1,
    Blue = 2,
}

public record struct QxuSize(int W, int H);

public class QxuNum
{
    public int Id { get; set; }

    public int I { get; set; }

    public int J { get; set; }

    public int K { get; set; }

    public int? N { get; set; }

    public long L { get; set; }

    public decimal Dec { get; set; }

    public double Dbl { get; set; }

    public string Name { get; set; } = "";

    public string? Note { get; set; }

    public bool Active { get; set; }

    public bool? P { get; set; }

    public bool? Q { get; set; }

    public QxuTier Tier { get; set; }

    public QxuTier? OptTier { get; set; }

    /// <summary>Stored as text (HasConversion&lt;string&gt;).</summary>
    public QxuTier TextTier { get; set; }

    public QxuFlags Flags { get; set; }

    public DateOnly? Day { get; set; }

    public DateTime At { get; set; }

    public DateTime? MaybeAt { get; set; }

    public DateTimeOffset AtOffset { get; set; }

    public TimeSpan Span { get; set; }

    public byte B { get; set; }

    public byte? OptB { get; set; }

    public short? OptS { get; set; }

    public float? OptF { get; set; }

    public sbyte SB { get; set; }

    public ushort US { get; set; }

    public char Grade { get; set; }

    public Guid? G { get; set; }

    public QxuSize? Opt { get; set; }
}

public class QxuDoc
{
    public int Id { get; set; }

    public string Title { get; set; } = "";

    public bool IsDeleted { get; set; }

    public List<QxuDocRef> Refs { get; set; } = [];
}

public class QxuDocRef
{
    public int Id { get; set; }

    public int DocId { get; set; }

    public QxuDoc Doc { get; set; } = null!;

    [NotMapped]
    public string? Unused { get; set; }
}

public sealed class QxuContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<QxuNum> Nums { get; set; } = null!;

    public MicroSet<QxuDoc> Docs { get; set; } = null!;

    public MicroSet<QxuDocRef> DocRefs { get; set; } = null!;

    public static QxuContext Npgsql() => new(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);

    public static QxuContext SqlServer() => new(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

    public static QxuContext Create(string provider) => provider == "SqlServer" ? SqlServer() : Npgsql();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<QxuNum>(num =>
        {
            num.Property(n => n.TextTier).HasConversion<string>();
            num.ComplexProperty(n => n.Opt);
        });

        modelBuilder.Entity<QxuDoc>().HasQueryFilter("SoftDelete", d => !d.IsDeleted);
    }
}
