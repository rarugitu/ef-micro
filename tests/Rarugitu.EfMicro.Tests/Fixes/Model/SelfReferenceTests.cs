using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using static Rarugitu.EfMicro.Tests.Fixes.Model.ModelFixHelpers;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>M-9: self-referencing and [InverseProperty]-on-one-side relationships pair by convention; clear messages.</summary>
public class SelfReferenceTests
{
    [Fact]
    public void Self_referencing_manager_and_reports_pair_into_one_relationship()
    {
        using var db = new MfEmployeesDb(Options(postgres: true));
        var employee = db.Entity<MfEmployee>();
        var manager = employee.FindNavigation(nameof(MfEmployee.Manager))!;

        Assert.Single(employee.ForeignKeys);
        Assert.Equal(["ManagerId"], manager.ForeignKey.Properties.Select(p => p.Name));
        Assert.Same(employee.FindNavigation(nameof(MfEmployee.Reports)), manager.Inverse);
        Assert.Contains("\"ManagerId\"", db.Employees.Include(e => e.Reports).ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    public void InverseProperty_on_the_collection_side_only_pairs_both_navigations()
    {
        using var db = new MfPostsDb(Options());
        var post = db.Entity<MfPost>();

        Assert.Equal("Authored", post.FindNavigation(nameof(MfPost.Author))!.Inverse!.Name);
        Assert.Equal("Edited", post.FindNavigation(nameof(MfPost.Editor))!.Inverse!.Name);
        Assert.Equal(["AuthorId"], post.FindNavigation(nameof(MfPost.Author))!.ForeignKey.Properties.Select(p => p.Name));
        Assert.Equal(["EditorId"], post.FindNavigation(nameof(MfPost.Editor))!.ForeignKey.Properties.Select(p => p.Name));
    }

    [Fact]
    public void Ambiguous_self_reference_reports_one_ambiguity_and_no_missing_fk_noise()
    {
        var message = ModelError(o => new MfAmbiguousEmployeesDb(o));

        Assert.Contains("ambiguous inverse", message);
        Assert.DoesNotContain("has no foreign key property", message);
        Assert.Single(message.Split('\n'), l => l.StartsWith("- ", StringComparison.Ordinal));
    }

    [Fact]
    public void Primary_key_that_is_the_only_fk_candidate_is_explained()
    {
        var message = ModelError(o => new MfKeyAsFkDb(o));

        Assert.Contains("'MfKeyAsFkChild.MfKeyAsFkParentId' matches by name but is the primary key of 'MfKeyAsFkChild'", message);
        Assert.DoesNotContain("add 'MfKeyAsFkParentId'", message);
    }
}

public class MfEmployee
{
    public int Id { get; set; }

    public int? ManagerId { get; set; }

    public MfEmployee? Manager { get; set; }

    public List<MfEmployee> Reports { get; set; } = [];
}

public class MfAmbiguousEmployee
{
    public int Id { get; set; }

    public int? ManagerId { get; set; }

    public int? MentorId { get; set; }

    public MfAmbiguousEmployee? Manager { get; set; }

    public MfAmbiguousEmployee? Mentor { get; set; }

    public List<MfAmbiguousEmployee> Reports { get; set; } = [];
}

public class MfPerson2
{
    public int Id { get; set; }

    [InverseProperty(nameof(MfPost.Author))]
    public List<MfPost> Authored { get; set; } = [];

    [InverseProperty(nameof(MfPost.Editor))]
    public List<MfPost> Edited { get; set; } = [];
}

public class MfPost
{
    public int Id { get; set; }

    public int AuthorId { get; set; }

    public int? EditorId { get; set; }

    public MfPerson2? Author { get; set; }

    public MfPerson2? Editor { get; set; }
}

public class MfKeyAsFkParent
{
    public int Id { get; set; }

    public List<MfKeyAsFkChild> Children { get; set; } = [];
}

public class MfKeyAsFkChild
{
    [Key]
    public int MfKeyAsFkParentId { get; set; }
}

public sealed class MfEmployeesDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfEmployee> Employees { get; set; } = null!;
}

public sealed class MfAmbiguousEmployeesDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfAmbiguousEmployee> Employees { get; set; } = null!;
}

public sealed class MfPostsDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfPost> Posts { get; set; } = null!;
}

public sealed class MfKeyAsFkDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfKeyAsFkParent> Parents { get; set; } = null!;
}
