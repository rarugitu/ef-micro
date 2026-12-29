using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>Columns both databases have.</summary>
public class PvRow
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public bool A { get; set; }

    public bool B { get; set; }

    public bool? C { get; set; }

    public ulong U { get; set; }

    public ulong? OptU { get; set; }

    public int? N { get; set; }

    public float F { get; set; }

    public float? OptF { get; set; }

    public short Sh { get; set; }

    public sbyte Sb { get; set; }

    public long L { get; set; }

    public double Dbl { get; set; }

    [Precision(18, 4)]
    public decimal D4 { get; set; }

    [Precision(5, 2)]
    public decimal D5 { get; set; }

    /// <summary>A number as text.</summary>
    public string Num { get; set; } = "";

    [MaxLength(5)]
    public string Code { get; set; } = "";

    public string? Note { get; set; }

    /// <summary>UTC.</summary>
    public DateTime At { get; set; }

    [Column(TypeName = "date")]
    public DateTime Day { get; set; }
}

public sealed class PvDb(MicroContextOptions<PvDb> options) : MicroContext(options)
{
    public MicroSet<PvRow> PvRows { get; set; } = null!;
}

/// <summary>PostgreSQL date and time columns, and the <c>xmin</c> row version.</summary>
public class PvPgTime
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    [Column(TypeName = "timestamp")]
    public DateTime Ts { get; set; }

    [Column(TypeName = "date")]
    public DateTime Day { get; set; }

    [Column(TypeName = "date")]
    public DateTime Day2 { get; set; }

    public DateTime Tz { get; set; }

    public DateTime Tz2 { get; set; }

    public DateTimeOffset Off { get; set; }

    public TimeSpan Span { get; set; }

    [Timestamp]
    public uint Version { get; set; }
}

public sealed class PvPgDb(MicroContextOptions<PvPgDb> options) : MicroContext(options)
{
    public MicroSet<PvPgTime> PvPgTimes { get; set; } = null!;
}

/// <summary>SQL Server character and date/time types.</summary>
public class PvSqlRow
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    [Column(TypeName = "char(6)")]
    public string Ch { get; set; } = "";

    [Column(TypeName = "nchar(6)")]
    public string NCh { get; set; } = "";

    [MaxLength(4000)]
    public string Big { get; set; } = "";

    [Column(TypeName = "varchar(8000)")]
    public string AnsiBig { get; set; } = "";

    [MaxLength(20)]
    public string Pad { get; set; } = "";

    [Column(TypeName = "smalldatetime")]
    public DateTime Small { get; set; }

    [Column(TypeName = "datetime")]
    public DateTime Legacy { get; set; }

    [Column(TypeName = "datetime2(0)")]
    public DateTime Whole { get; set; }

    public DateTimeOffset Off { get; set; }
}

public sealed class PvSqlDb(MicroContextOptions<PvSqlDb> options) : MicroContext(options)
{
    public MicroSet<PvSqlRow> PvSqlRows { get; set; } = null!;
}
