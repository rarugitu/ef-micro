namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

public class WritesUnitFolder
{
    public int Id { get; set; }

    public bool IsShared { get; set; }

    public List<WritesUnitFile> Files { get; set; } = [];
}

public class WritesUnitFile
{
    public int Id { get; set; }

    public int FolderId { get; set; }

    public WritesUnitFolder? Folder { get; set; }

    public bool IsHidden { get; set; }
}

/// <summary>A context whose model has one query filter; one subclass per variant, since models are cached per context type.</summary>
public abstract class WritesUnitFilterContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<WritesUnitFile> Files { get; set; } = null!;

    public MicroSet<WritesUnitFolder> Folders { get; set; } = null!;

    public static WritesUnitFilterContext Create(string variant)
    {
        var options = new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options;
        return variant switch
        {
            "reference" => new WritesUnitReferenceFilterContext(options),
            "collection" => new WritesUnitCollectionFilterContext(options),
            "read-only" => new WritesUnitReadOnlyFilterContext(options),
            _ => new WritesUnitColumnFilterContext(options),
        };
    }
}

public sealed class WritesUnitReferenceFilterContext(MicroContextOptions options) : WritesUnitFilterContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WritesUnitFile>().HasQueryFilter("Shared", f => f.Folder!.IsShared, applyToWrites: true);
}

public sealed class WritesUnitCollectionFilterContext(MicroContextOptions options) : WritesUnitFilterContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WritesUnitFolder>().HasQueryFilter("HasVisible", f => f.Files.Any(x => !x.IsHidden), applyToWrites: true);
}

public sealed class WritesUnitReadOnlyFilterContext(MicroContextOptions options) : WritesUnitFilterContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WritesUnitFile>().HasQueryFilter("Shared", f => f.Folder!.IsShared);
}

public sealed class WritesUnitColumnFilterContext(MicroContextOptions options) : WritesUnitFilterContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WritesUnitFile>().HasQueryFilter("Visible", f => !f.IsHidden, applyToWrites: true);
}

/// <summary>W-13: a write-applied filter that uses a navigation is a model error, reported before the first write.</summary>
public sealed class WriteFilterValidationTests
{
    [Theory]
    [InlineData("reference", "Folder", "Shared", "WritesUnitFile")]
    [InlineData("collection", "Files", "HasVisible", "WritesUnitFolder")]
    public void Navigation_in_a_write_filter_fails_model_validation(string variant, string navigation, string filter, string entity)
    {
        using var db = WritesUnitFilterContext.Create(variant);

        var error = Assert.Throws<InvalidOperationException>(() => db.Files.ToQueryString());

        Assert.Contains($"The query filter '{filter}' on '{entity}' is applied to writes (applyToWrites: true) but uses the navigation '{navigation}' (FLT-5).", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("read-only")]
    [InlineData("columns")]
    public void Read_only_navigation_filters_and_column_write_filters_are_valid(string variant)
    {
        using var db = WritesUnitFilterContext.Create(variant);

        Assert.Contains("SELECT", db.Files.ToQueryString(), StringComparison.Ordinal);
    }
}
