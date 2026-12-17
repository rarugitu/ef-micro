namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

public class WritesUnitAudited
{
    public int Id { get; set; }

    public string Title { get; set; } = "";

    public decimal Rate { get; set; }

    public string Code { get; set; } = "";

    public DateTime Stamp { get; set; }
}

public sealed class WritesUnitAuditedContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<WritesUnitAudited> Audited { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var audited = modelBuilder.Entity<WritesUnitAudited>();
        audited.HasTrigger("audit");
        audited.Property(a => a.Rate).HasPrecision(10, 4).ValueGeneratedOnAdd();
        audited.Property(a => a.Code).HasMaxLength(12).IsUnicode(false).ValueGeneratedOnAdd();
        audited.Property(a => a.Stamp).HasColumnType("datetime2(3)").ValueGeneratedOnAddOrUpdate();
    }
}

/// <summary>W-13: the table variables used to read back values from tables with triggers use the configured store types and facets.</summary>
public sealed class TriggerTableVariableTests
{
    [Fact]
    public void Table_variable_columns_use_the_configured_store_types()
    {
        using var db = new WritesUnitAuditedContext(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

        Assert.Equal(
            """
            DECLARE @inserted0 TABLE ([Id] int, [Rate] decimal(10,4), [Code] varchar(12), [Stamp] datetime2(3));
            INSERT INTO [Audited] ([Title])
            OUTPUT INSERTED.[Id], INSERTED.[Rate], INSERTED.[Code], INSERTED.[Stamp]
            INTO @inserted0
            VALUES (@p0);
            SELECT [t].[Id], [t].[Rate], [t].[Code], [t].[Stamp] FROM @inserted0 AS [t];
            """,
            db.InsertSql<WritesUnitAudited>());
    }
}
