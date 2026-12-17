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
