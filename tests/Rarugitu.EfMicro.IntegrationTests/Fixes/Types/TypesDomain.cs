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
