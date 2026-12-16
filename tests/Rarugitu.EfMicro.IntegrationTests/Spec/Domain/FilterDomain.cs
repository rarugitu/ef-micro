namespace Rarugitu.EfMicro.IntegrationTests.Spec.Domain;

// Global query filter domain (FLT). Docs have two named filters: "SoftDelete" and "Tenant" (applyToWrites).

public static class Tenants
{
    public static readonly Guid A = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    public static readonly Guid B = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
}

public class Folder
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public List<Doc> Docs { get; set; } = [];
}

public class Doc
{
    public int Id { get; set; }

    public int FolderId { get; set; }

    public Folder? Folder { get; set; }

    public required string Title { get; set; }

    public bool IsDeleted { get; set; }

    public Guid TenantId { get; set; }
}

/// <summary>Has no filter of its own; its required navigation points at the filtered <see cref="Doc"/>.</summary>
public class DocRef
{
    public int Id { get; set; }

    public int DocId { get; set; }

    public Doc Doc { get; set; } = null!;

    public required string Label { get; set; }
}

/// <summary>A single unnamed filter (FLT-1).</summary>
public class Memo
{
    public int Id { get; set; }

    public required string Text { get; set; }

    public bool IsArchived { get; set; }
}

public sealed class FilterDb(MicroContextOptions<FilterDb> options) : MicroContext(options)
{
    public const string SoftDelete = "SoftDelete";

    public const string Tenant = "Tenant";

    /// <summary>Read per context instance by the Tenant filter (FLT-3).</summary>
    public Guid TenantId { get; set; } = Tenants.A;

    public MicroSet<Folder> Folders { get; set; } = null!;

    public MicroSet<Doc> Docs { get; set; } = null!;

    public MicroSet<DocRef> DocRefs { get; set; } = null!;

    public MicroSet<Memo> Memos { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Doc>(doc =>
        {
            doc.HasQueryFilter(SoftDelete, d => !d.IsDeleted);
            doc.HasQueryFilter(Tenant, d => d.TenantId == TenantId, applyToWrites: true);
        });

        modelBuilder.Entity<Memo>().HasQueryFilter(m => !m.IsArchived);
    }
}
