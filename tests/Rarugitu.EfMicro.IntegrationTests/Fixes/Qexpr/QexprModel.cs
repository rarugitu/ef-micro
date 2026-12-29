namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Qexpr;

// The model of the expression-translation fixes (qexpr area). Every query result is compared with LINQ to Objects over
// QexprSeed, which is also what the fixture inserts.

public enum QxTier
{
    Bronze,
    Silver,
    Gold,
}

[Flags]
public enum QxFlags
{
    None = 0,
    Red = 1,
    Blue = 2,
}

public record struct QxSize(int W, int H);

public class QxNum
{
    public int Id { get; set; }

    public int I { get; set; }

    public int J { get; set; }

    public int K { get; set; }

    public int? N { get; set; }

    public decimal Dec { get; set; }

    public double Dbl { get; set; }

    public string Name { get; set; } = "";

    public string? Note { get; set; }

    public bool Active { get; set; }

    public bool? P { get; set; }

    public bool? Q { get; set; }

    public QxTier Tier { get; set; }

    public QxTier? OptTier { get; set; }

    /// <summary>Stored as text (HasConversion&lt;string&gt;).</summary>
    public QxTier TextTier { get; set; }

    public QxFlags Flags { get; set; }

    public DateOnly? Day { get; set; }

    /// <summary>UTC.</summary>
    public DateTime At { get; set; }

    public DateTime? MaybeAt { get; set; }

    /// <summary>Under 24 hours (SQL Server stores TimeSpan as time).</summary>
    public TimeSpan Span { get; set; }

    public byte B { get; set; }

    public byte? OptB { get; set; }

    public short? OptS { get; set; }

    public float? OptF { get; set; }

    public sbyte SB { get; set; }

    public ushort US { get; set; }

    public char Grade { get; set; }

    public Guid? G { get; set; }

    public QxSize? Opt { get; set; }

    /// <summary>References to documents (some soft-deleted) for Q-8 collection Include tests.</summary>
    public List<QxDocRef> Refs { get; set; } = [];
}

public class QxDoc
{
    public int Id { get; set; }

    public string Title { get; set; } = "";

    public bool IsDeleted { get; set; }
}

public class QxDocRef
{
    public int Id { get; set; }

    public int DocId { get; set; }

    public int NumId { get; set; }

    public QxDoc Doc { get; set; } = null!;
}

public sealed class QexprContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<QxNum> Nums { get; set; } = null!;

    public MicroSet<QxDoc> Docs { get; set; } = null!;

    public MicroSet<QxDocRef> DocRefs { get; set; } = null!;

    public MicroSet<QxCast> Casts { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<QxNum>(num =>
        {
            num.ToTable("QxNums");
            num.Property(n => n.Id).ValueGeneratedNever();
            num.Property(n => n.Dec).HasPrecision(18, 4);
            num.Property(n => n.TextTier).HasConversion<string>().HasMaxLength(20);
            num.ComplexProperty(n => n.Opt);
            num.HasMany(n => n.Refs).WithOne().HasForeignKey(r => r.NumId);
        });

        modelBuilder.Entity<QxDoc>(doc =>
        {
            doc.ToTable("QxDocs");
            doc.Property(d => d.Id).ValueGeneratedNever();
            doc.HasQueryFilter("SoftDelete", d => !d.IsDeleted);
        });

        modelBuilder.Entity<QxDocRef>(docRef =>
        {
            docRef.ToTable("QxDocRefs");
            docRef.Property(r => r.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<QxCast>(cast =>
        {
            cast.ToTable("QxCasts");
            cast.Property(c => c.Id).ValueGeneratedNever();
            cast.Property(c => c.TextState).HasConversion<string>().HasMaxLength(20);
            cast.Property(c => c.OptTextState).HasConversion<string>().HasMaxLength(20);
            cast.Property(c => c.LongState).HasConversion<long>();
            cast.Property(c => c.CastState).HasConversion(v => (short)v, v => (QxState)v);
            cast.Property(c => c.NumFlag).HasConversion<int>();
            cast.Property(c => c.OptDec).HasPrecision(18, 4);
            cast.HasMany(c => c.Items).WithOne().HasForeignKey(i => i.CastId);
        });

        modelBuilder.Entity<QxCastItem>(item =>
        {
            item.ToTable("QxCastItems");
            item.Property(i => i.Id).ValueGeneratedNever();
        });
    }
}

/// <summary>The seed rows. Tests never change them.</summary>
public static class QexprSeed
{
    public static readonly Guid G1 = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    public static readonly Guid G2 = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    public static readonly QxNum[] Nums =
    [
        new()
        {
            Id = 1, I = 7, J = 3, K = -2, N = null, Dec = 12.75m, Dbl = 2.5, Name = "Alice", Note = null, Active = true, P = null, Q = true,
            Tier = QxTier.Gold, OptTier = null, TextTier = QxTier.Gold, Flags = QxFlags.Red | QxFlags.Blue, Day = null,
            At = Utc(2024, 1, 10, 8, 30, 0), MaybeAt = Utc(2024, 1, 9, 8, 0, 0), Span = new TimeSpan(1, 30, 0),
            B = 5, OptB = null, OptS = null, OptF = 1.5f, SB = -3, US = 600, Grade = 'A', G = null, Opt = null,
        },
        new()
        {
            Id = 2, I = -5, J = 2, K = 9, N = 4, Dec = -3.5m, Dbl = -1.75, Name = "Bob", Note = "x", Active = false, P = true, Q = false,
            Tier = QxTier.Bronze, OptTier = QxTier.Silver, TextTier = QxTier.Bronze, Flags = QxFlags.None, Day = new DateOnly(2024, 2, 29),
            At = Utc(2024, 3, 1, 0, 0, 0), MaybeAt = null, Span = new TimeSpan(0, 0, 10),
            B = 200, OptB = 9, OptS = -300, OptF = null, SB = 7, US = 2, Grade = 'C', G = G1, Opt = new QxSize(3, 4),
        },
        new()
        {
            Id = 3, I = 12, J = -4, K = 5, N = null, Dec = 0.5m, Dbl = 0.49, Name = "Cy", Note = "x", Active = true, P = false, Q = null,
            Tier = QxTier.Silver, OptTier = QxTier.Gold, TextTier = QxTier.Silver, Flags = QxFlags.Red, Day = new DateOnly(2023, 12, 31),
            At = Utc(2023, 12, 31, 23, 59, 59), MaybeAt = Utc(2023, 12, 30, 12, 0, 0), Span = new TimeSpan(23, 59, 59),
            B = 17, OptB = 1, OptS = 7, OptF = -0.25f, SB = 0, US = 0, Grade = 'B', G = G2, Opt = new QxSize(0, 0),
        },
        new()
        {
            Id = 4, I = 0, J = 6, K = -7, N = 0, Dec = 99.9999m, Dbl = 1000, Name = "Dee", Note = null, Active = false, P = null, Q = null,
            Tier = QxTier.Gold, OptTier = null, TextTier = QxTier.Gold, Flags = QxFlags.Blue, Day = new DateOnly(2024, 1, 1),
            At = Utc(2024, 6, 15, 12, 0, 0), MaybeAt = null, Span = TimeSpan.Zero,
            B = 0, OptB = 1, OptS = null, OptF = null, SB = -128, US = 65535, Grade = 'B', G = G1, Opt = new QxSize(5, 1),
        },
        new()
        {
            Id = 5, I = 1, J = 1, K = 1, N = -2, Dec = -0.5m, Dbl = -2.5, Name = "Eve", Note = "y", Active = true, P = true, Q = true,
            Tier = QxTier.Bronze, OptTier = QxTier.Bronze, TextTier = QxTier.Bronze, Flags = QxFlags.None, Day = null,
            At = Utc(2024, 1, 10, 9, 0, 0), MaybeAt = Utc(2024, 1, 10, 9, 0, 0), Span = new TimeSpan(0, 45, 0),
            B = 255, OptB = null, OptS = 32000, OptF = 3f, SB = 127, US = 1000, Grade = 'E', G = null, Opt = null,
        },
        new()
        {
            Id = 6, I = -9, J = -8, K = 3, N = 7, Dec = 7.25m, Dbl = 3.7, Name = "Fay", Note = "", Active = false, P = false, Q = true,
            Tier = QxTier.Silver, OptTier = null, TextTier = QxTier.Silver, Flags = QxFlags.None, Day = new DateOnly(2024, 2, 29),
            At = Utc(2024, 2, 29, 18, 15, 30), MaybeAt = Utc(2024, 3, 2, 18, 15, 30), Span = new TimeSpan(12, 0, 0),
            B = 17, OptB = 200, OptS = 0, OptF = null, SB = 1, US = 600, Grade = 'D', G = G2, Opt = new QxSize(2, 8),
        },
    ];

    public static readonly QxDoc[] Docs =
    [
        new() { Id = 1, Title = "a", IsDeleted = false },
        new() { Id = 2, Title = "b", IsDeleted = true },
        new() { Id = 3, Title = "c", IsDeleted = false },
    ];

    public static readonly QxDocRef[] DocRefs =
    [
        new() { Id = 1, DocId = 1, NumId = 1 },
        new() { Id = 2, DocId = 2, NumId = 1 },
        new() { Id = 3, DocId = 3, NumId = 2 },
        new() { Id = 4, DocId = 2, NumId = 2 },
    ];

    private static DateTime Utc(int year, int month, int day, int hour, int minute, int second) => new(year, month, day, hour, minute, second, DateTimeKind.Utc);
}
