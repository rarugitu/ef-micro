namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

public class WritesUnitAudited
{
    public string Code { get; set; } = "";

    public int Number { get; set; }

    public string Title { get; set; } = "";

    public decimal Rate { get; set; }

    public DateTime Stamp { get; set; }
}

public class WritesUnitReading
{
    public int Sensor { get; set; }

    public DateTime At { get; set; }

    public int Revision { get; set; }
}

public sealed class WritesUnitAuditedContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<WritesUnitAudited> Audited { get; set; } = null!;

    public MicroSet<WritesUnitReading> Readings { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var reading = modelBuilder.Entity<WritesUnitReading>();
        reading.HasTrigger("audit");
        reading.HasKey(r => new { r.Sensor, r.At });
        reading.Property(r => r.At).HasColumnType("datetime2(3)");
        reading.Property(r => r.Revision).ValueGeneratedOnAddOrUpdate();

        var audited = modelBuilder.Entity<WritesUnitAudited>();
        audited.HasTrigger("audit");
        audited.Property(a => a.Rate).HasPrecision(10, 4).ValueGeneratedOnAdd();
        audited.HasKey(a => new { a.Code, a.Number });
        audited.Property(a => a.Code).HasMaxLength(12).IsUnicode(false).ValueGeneratedOnAdd();
        audited.Property(a => a.Stamp).HasColumnType("datetime2(3)").ValueGeneratedOnAddOrUpdate();
    }
}

/// <summary>
/// W-13: the table variable that holds a generated key of a table with triggers uses the configured store type and facets.
/// The other values, and the key columns the caller assigned, are read from and compared with the table itself.
/// </summary>
public sealed class TriggerTableVariableTests
{
    [Fact]
    public void Table_variable_columns_use_the_configured_store_types()
    {
        using var db = new WritesUnitAuditedContext(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

        Assert.Equal(
            """
            DECLARE @inserted0 TABLE ([Code] varchar(12));
            INSERT INTO [Audited] ([Number], [Title])
            OUTPUT INSERTED.[Code]
            INTO @inserted0
            VALUES (@p0, @p1);
            SELECT [t].[Code], [t].[Rate], [t].[Stamp] FROM [Audited] AS [t] INNER JOIN @inserted0 AS [i] ON [t].[Code] = [i].[Code] WHERE @@ROWCOUNT = 1 AND [t].[Number] = @p0;
            """,
            db.InsertSql<WritesUnitAudited>());
    }

    [Fact]
    public void An_assigned_date_and_time_key_is_read_back_as_the_column_stored_it()
    {
        // The parameter has 7 fractional digits and the column rounds them, so comparing the two would not find the row.
        using var db = new WritesUnitAuditedContext(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

        Assert.Equal(
            """
            DECLARE @inserted0 TABLE ([At] datetime2(3));
            INSERT INTO [Readings] ([Sensor], [At])
            OUTPUT INSERTED.[At]
            INTO @inserted0
            VALUES (@p0, @p1);
            SELECT [t].[Revision] FROM [Readings] AS [t] INNER JOIN @inserted0 AS [i] ON [t].[At] = [i].[At] WHERE @@ROWCOUNT = 1 AND [t].[Sensor] = @p0;
            """,
            db.InsertSql<WritesUnitReading>());
    }
}
