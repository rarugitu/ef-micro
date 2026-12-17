namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

public class TypesJob
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public TimeSpan Timeout { get; set; }
}

public sealed class TypesJobDb(MicroContextOptions<TypesJobDb> options) : MicroContext(options)
{
    public MicroSet<TypesJob> TypesJobs { get; set; } = null!;
}

public class TypesEvent
{
    public int Id { get; set; }

    public DateTime At { get; set; }

    public DateTime? AtOrNull { get; set; }
}

public sealed class TypesEventDb(MicroContextOptions<TypesEventDb> options) : MicroContext(options)
{
    public MicroSet<TypesEvent> TypesEvents { get; set; } = null!;
}

/// <summary>A decimal without configured precision: decimal(18,2) on SQL Server (like EF Core), numeric on PostgreSQL.</summary>
public class TypesDecimal
{
    public int Id { get; set; }

    public decimal Plain { get; set; }

    public int Qty { get; set; }

    public double Ratio { get; set; }
}

public sealed class TypesDecimalDb(MicroContextOptions<TypesDecimalDb> options) : MicroContext(options)
{
    public MicroSet<TypesDecimal> TypesDecimals { get; set; } = null!;
}

/// <summary>One column per type whose constants are sent as parameters (S-5).</summary>
public class TypesValue
{
    public int Id { get; set; }

    public string Text { get; set; } = "";

    public char Code { get; set; }

    public byte[] Data { get; set; } = [];

    public DateTime At { get; set; }

    public DateTimeOffset AtOffset { get; set; }

    public DateOnly Day { get; set; }

    public TimeOnly Time { get; set; }

    public TimeSpan Span { get; set; }

    public Guid Uid { get; set; }

    [Precision(18, 4)]
    public decimal Amount { get; set; }
}

public sealed class TypesValueDb(MicroContextOptions<TypesValueDb> options) : MicroContext(options)
{
    public MicroSet<TypesValue> TypesValues { get; set; } = null!;
}

/// <summary>A write filter (FLT-5) with a string constant: it is sent as a parameter of UpdateAsync/DeleteAsync too.</summary>
public sealed class TypesFilteredValueDb(MicroContextOptions<TypesFilteredValueDb> options) : MicroContext(options)
{
    public MicroSet<TypesValue> TypesValues { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<TypesValue>().HasQueryFilter("unlocked", v => v.Text != "it's a \\ back", applyToWrites: true);
}

public enum TypesMood
{
    Sad,
    Happy,
}

/// <summary>PostgreSQL store types configured with HasColumnType / [Column(TypeName)] (S-3).</summary>
public class TypesPgStoreType
{
    public int Id { get; set; }

    public string Json { get; set; } = "";

    public string JsonText { get; set; } = "";

    public string Ci { get; set; } = "";

    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "timestamp without time zone")]
    public DateTime Local { get; set; }

    public DateTime LocalShort { get; set; }

    public DateTime Instant { get; set; }

    public DateTime Day { get; set; }

    public Guid Uid { get; set; }

    public decimal Amount { get; set; }

    public string Code { get; set; } = "";

    public string Fixed { get; set; } = "";

    public TypesMood Mood { get; set; }

    /// <summary>A native enum read and written as its label, with no converter.</summary>
    public string MoodName { get; set; } = "";
}

public sealed class TypesPgStoreTypeDb(MicroContextOptions<TypesPgStoreTypeDb> options) : MicroContext(options)
{
    public MicroSet<TypesPgStoreType> TypesPgStoreTypes { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var row = modelBuilder.Entity<TypesPgStoreType>();
        row.Property(r => r.Json).HasColumnType("jsonb");
        row.Property(r => r.JsonText).HasColumnType("json");
        row.Property(r => r.Ci).HasColumnType("citext");
        row.Property(r => r.LocalShort).HasColumnType("timestamp(3)");
        row.Property(r => r.Instant).HasColumnType("timestamptz");
        row.Property(r => r.Day).HasColumnType("date");
        row.Property(r => r.Uid).HasColumnType("uuid");
        row.Property(r => r.MoodName).HasColumnType("types_mood");
        row.Property(r => r.Amount).HasColumnType("numeric(10,3)");
        row.Property(r => r.Code).HasColumnType("varchar(10)");
        row.Property(r => r.Fixed).HasColumnType("char(4)");
        row.Property(r => r.Mood).HasConversion<string>().HasColumnType("types_mood");
    }
}

/// <summary>SQL Server store types configured with HasColumnType / [Column(TypeName)] (S-3).</summary>
public class TypesSqlStoreType
{
    public int Id { get; set; }

    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(19,4)")]
    public decimal Amount { get; set; }

    public decimal Numeric { get; set; }

    public decimal Money { get; set; }

    public decimal SmallMoney { get; set; }

    public string Ansi { get; set; } = "";

    public string AnsiFixed { get; set; } = "";

    public string Unicode { get; set; } = "";

    public string UnicodeFixed { get; set; } = "";

    public string Text { get; set; } = "";

    public string NText { get; set; } = "";

    public DateTime Legacy { get; set; }

    public DateTime Small { get; set; }

    public DateTime Precise { get; set; }

    public DateTime Day { get; set; }

    public TimeSpan Time { get; set; }

    public byte[] Fixed { get; set; } = [];
}

public sealed class TypesSqlStoreTypeDb(MicroContextOptions<TypesSqlStoreTypeDb> options) : MicroContext(options)
{
    public MicroSet<TypesSqlStoreType> TypesSqlStoreTypes { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var row = modelBuilder.Entity<TypesSqlStoreType>();
        row.Property(r => r.Numeric).HasColumnType("numeric(10,3)");
        row.Property(r => r.Money).HasColumnType("money");
        row.Property(r => r.SmallMoney).HasColumnType("smallmoney");
        row.Property(r => r.Ansi).HasColumnType("varchar(20)");
        row.Property(r => r.AnsiFixed).HasColumnType("char(4)");
        row.Property(r => r.Unicode).HasColumnType("nvarchar(20)");
        row.Property(r => r.UnicodeFixed).HasColumnType("nchar(4)");
        row.Property(r => r.Text).HasColumnType("text");
        row.Property(r => r.NText).HasColumnType("ntext");
        row.Property(r => r.Legacy).HasColumnType("datetime");
        row.Property(r => r.Small).HasColumnType("smalldatetime");
        row.Property(r => r.Precise).HasColumnType("datetime2(3)");
        row.Property(r => r.Day).HasColumnType("date");
        row.Property(r => r.Time).HasColumnType("time(3)");
        row.Property(r => r.Fixed).HasColumnType("binary(4)");
    }
}
