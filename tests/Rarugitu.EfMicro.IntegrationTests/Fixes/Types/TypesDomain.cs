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
