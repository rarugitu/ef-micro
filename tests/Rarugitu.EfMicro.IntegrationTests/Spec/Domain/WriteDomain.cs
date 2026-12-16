using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Rarugitu.EfMicro.IntegrationTests.Spec.Domain;

// Write-side domain (WRT, TX, CON). Tests insert their own rows and tell them apart by a unique Batch/Name value.

/// <summary>Identity key, database defaults, a computed column and a row version (WRT-1, CON-1).</summary>
public class Gadget
{
    public int Id { get; set; }

    public required string Name { get; set; }

    [MaxLength(64)]
    public required string Batch { get; set; }

    [Precision(18, 2)]
    public decimal Price { get; set; }

    public int Quantity { get; set; }

    /// <summary>Database default 'new' (configured with ValueGeneratedOnAdd).</summary>
    public string? Status { get; set; }

    /// <summary>Database default now() (configured with ValueGeneratedOnAdd).</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Computed column Price * Quantity.</summary>
    [DatabaseGenerated(DatabaseGeneratedOption.Computed)]
    public decimal TotalValue { get; set; }

    public string? Notes { get; set; }

    /// <summary>SQL Server rowversion (ignored on PostgreSQL).</summary>
    public byte[]? RowVersion { get; set; }

    /// <summary>PostgreSQL xmin (ignored on SQL Server).</summary>
    public uint Xmin { get; set; }
}

/// <summary>Client-generated Guid key (MAP-10).</summary>
public class GuidThing
{
    public Guid Id { get; set; }

    public required string Name { get; set; }
}

/// <summary>Application-managed version counter (CON-2).</summary>
public class VersionedDoc
{
    public int Id { get; set; }

    public required string Title { get; set; }

    [ConcurrencyCheck]
    public int Version { get; set; }
}

/// <summary>Batched inserts (WRT-2). (Batch, Seq) is unique in the database.</summary>
public class BulkRow
{
    public int Id { get; set; }

    [MaxLength(64)]
    public required string Batch { get; set; }

    public int Seq { get; set; }

    public string? Payload { get; set; }
}

/// <summary>No concurrency token: UpdateAsync overwrites every column (PRD §11).</summary>
public class PlainRow
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public string? Notes { get; set; }

    public int Counter { get; set; }
}

public class Parent
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public List<Child> Children { get; set; } = [];
}

public class Child
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public Parent? Parent { get; set; }

    public required string Name { get; set; }
}

/// <summary>Composite key with a non-key column (MAP-7, WRT-3).</summary>
[PrimaryKey(nameof(StudentId), nameof(CourseId))]
public class Enrollment
{
    public int StudentId { get; set; }

    [MaxLength(20)]
    public required string CourseId { get; set; }

    public int Grade { get; set; }
}

/// <summary>A table with an AFTER INSERT/UPDATE trigger (WRT-7).</summary>
public class TriggeredRow
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public int Score { get; set; }
}

public sealed class WriteDb : MicroContext
{
    public WriteDb(MicroContextOptions<WriteDb> options)
        : base(options)
        => IsSqlServer = options.Provider?.Name == "SqlServer";

    public bool IsSqlServer { get; }

    public MicroSet<Gadget> Gadgets { get; set; } = null!;

    public MicroSet<GuidThing> GuidThings { get; set; } = null!;

    public MicroSet<VersionedDoc> VersionedDocs { get; set; } = null!;

    public MicroSet<BulkRow> BulkRows { get; set; } = null!;

    public MicroSet<PlainRow> PlainRows { get; set; } = null!;

    public MicroSet<Parent> Parents { get; set; } = null!;

    public MicroSet<Child> Children { get; set; } = null!;

    public MicroSet<Enrollment> Enrollments { get; set; } = null!;

    public MicroSet<TriggeredRow> TriggeredRows { get; set; } = null!;

    public MicroSet<TypeRow> TypeRows { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Gadget>(gadget =>
        {
            gadget.Property(g => g.Status).ValueGeneratedOnAdd();
            gadget.Property(g => g.CreatedAt).ValueGeneratedOnAdd();
            if (IsSqlServer)
            {
                gadget.Property(g => g.RowVersion).IsRowVersion();
                gadget.Ignore(g => g.Xmin);
            }
            else
            {
                gadget.Property(g => g.Xmin).IsRowVersion();
                gadget.Ignore(g => g.RowVersion);
            }
        });

        modelBuilder.Entity<TriggeredRow>().HasTrigger("TR_TriggeredRows_Audit");
    }
}
