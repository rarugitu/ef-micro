using System.Collections.ObjectModel;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Query.Execution;

namespace Rarugitu.EfMicro.Tests.Fixes.Qexec;

/// <summary>
/// M-2 without generated code (this project does not run the source generator): Include fix-up fills or replaces every
/// collection navigation shape the model accepts through the reflection fallback, like the generated path; a navigation
/// that can neither be added to nor replaced fails at model validation.
/// </summary>
public class NavigationCollectionTests
{
    private static MicroContextOptions Options() => new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options;

    /// <summary>Fix-up as a query does it: the parent's navigation state receives kids, then the result is completed.</summary>
    private static TParent FixUp<TParent>(MicroContext db, TParent parent, params object[] kids)
        where TParent : class
    {
        var navigation = db.Model.GetEntityType(typeof(TParent)).Navigations.Single(n => n.IsCollection);
        var shaper = new ShaperContext(null!, 0);
        var state = shaper.GetNavigationState(parent, navigation);
        foreach (var kid in kids)
        {
            state.TryAddEntity(kid);
        }

        shaper.CompleteCollections();
        return parent;
    }

    [Fact]
    public void IEnumerable_and_IReadOnlyList_initialised_with_an_empty_array_are_replaced()
    {
        using var db = new QxrShapesDb(Options());
        var (a, b) = (new QxrEnumKid { Id = 1 }, new QxrEnumKid { Id = 2 });
        var parent = FixUp(db, new QxrEnumParent(), a, b);
        Assert.Equal([a, b], parent.Kids);
        Assert.IsType<List<QxrEnumKid>>(parent.Kids);

        var (c, d) = (new QxrRoListKid { Id = 1 }, new QxrRoListKid { Id = 2 });
        var roList = FixUp(db, new QxrRoListParent(), c, d);
        Assert.Equal([c, d], roList.Kids);
    }

    [Fact]
    public void Null_Collection_and_ObservableCollection_are_created_with_their_own_type()
    {
        using var db = new QxrShapesDb(Options());
        var kid = new QxrCollKid { Id = 1 };
        var parent = FixUp(db, new QxrCollParent(), kid);
        Assert.IsType<Collection<QxrCollKid>>(parent.Kids);
        Assert.Equal([kid], parent.Kids!);

        var observed = new QxrObsKid { Id = 1 };
        var observable = FixUp(db, new QxrObsParent(), observed);
        Assert.IsType<ObservableCollection<QxrObsKid>>(observable.Kids);
        Assert.Equal([observed], observable.Kids!);

        // Included collections are loaded even when empty.
        Assert.Empty(FixUp(db, new QxrCollParent()).Kids!);
    }

    [Fact]
    public void Read_only_wrapper_fills_its_backing_field()
    {
        using var db = new QxrShapesDb(Options());
        var (a, b) = (new QxrWrapKid { Id = 1 }, new QxrWrapKid { Id = 2 });
        var parent = FixUp(db, new QxrWrapParent(), a, b);
        Assert.Equal([a, b], parent.Kids);
    }

    [Fact]
    public void Arrays_are_written_with_existing_and_new_items()
    {
        using var db = new QxrShapesDb(Options());
        var existing = new QxrArrKid { Id = 1 };
        var (a, b) = (new QxrArrKid { Id = 2 }, new QxrArrKid { Id = 3 });
        var parent = FixUp(db, new QxrArrParent { Kids = [existing] }, a, existing, b);
        Assert.Equal([existing, a, b], parent.Kids);

        var empty = FixUp(db, new QxrArrParent { Kids = null! });
        Assert.Empty(empty.Kids);
    }

    [Fact]
    public void Get_only_auto_property_is_set_through_its_backing_field()
    {
        using var db = new QxrShapesDb(Options());
        var kid = new QxrGetOnlyKid { Id = 1 };
        var parent = FixUp(db, new QxrGetOnlyParent(), kid);
        Assert.Equal([kid], parent.Kids);
    }

    [Fact]
    public void A_read_only_navigation_without_setter_or_backing_field_is_a_model_error()
    {
        using var db = new QxrUnloadableDb(Options());
        var error = Assert.Throws<InvalidOperationException>(() => db.Model).Message;
        Assert.Contains("The collection navigation 'QxrUnloadableParent.Kids' of type 'IReadOnlyList<QxrUnloadableKid>' cannot be loaded", error, StringComparison.Ordinal);
        Assert.Contains("Add a setter", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_mutable_navigation_without_setter_fails_with_a_clear_message()
    {
        using var db = new QxrNullMutableDb(Options());
        var navigation = db.Model.GetEntityType(typeof(QxrNullMutableParent)).Navigations.Single(n => n.IsCollection);
        var error = Assert.Throws<InvalidOperationException>(() => new ShaperContext(null!, 0).GetNavigationState(new QxrNullMutableParent(), navigation));
        Assert.Contains("'QxrNullMutableParent.Kids' is null and has no setter or backing field", error.Message, StringComparison.Ordinal);
    }
}

public sealed class QxrEnumParent
{
    public int Id { get; set; }

    public IEnumerable<QxrEnumKid> Kids { get; set; } = [];
}

public sealed class QxrEnumKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxrEnumParent? Parent { get; set; }
}

public sealed class QxrRoListParent
{
    public int Id { get; set; }

    public IReadOnlyList<QxrRoListKid> Kids { get; set; } = [];
}

public sealed class QxrRoListKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxrRoListParent? Parent { get; set; }
}

public sealed class QxrCollParent
{
    public int Id { get; set; }

    public Collection<QxrCollKid>? Kids { get; set; }
}

public sealed class QxrCollKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxrCollParent? Parent { get; set; }
}

public sealed class QxrObsParent
{
    public int Id { get; set; }

    public ObservableCollection<QxrObsKid>? Kids { get; set; }
}

public sealed class QxrObsKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxrObsParent? Parent { get; set; }
}

public sealed class QxrWrapParent
{
    private readonly List<QxrWrapKid> _kids = [];

    public int Id { get; set; }

    public IReadOnlyCollection<QxrWrapKid> Kids => _kids.AsReadOnly();
}

public sealed class QxrWrapKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxrWrapParent? Parent { get; set; }
}

public sealed class QxrArrParent
{
    public int Id { get; set; }

    public QxrArrKid[] Kids { get; set; } = [];
}

public sealed class QxrArrKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxrArrParent? Parent { get; set; }
}

public sealed class QxrGetOnlyParent
{
    public int Id { get; set; }

    public IEnumerable<QxrGetOnlyKid> Kids { get; } = [];
}

public sealed class QxrGetOnlyKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxrGetOnlyParent? Parent { get; set; }
}

public sealed class QxrShapesDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<QxrEnumParent> EnumParents { get; set; } = null!;

    public MicroSet<QxrEnumKid> EnumKids { get; set; } = null!;

    public MicroSet<QxrRoListParent> RoListParents { get; set; } = null!;

    public MicroSet<QxrRoListKid> RoListKids { get; set; } = null!;

    public MicroSet<QxrCollParent> CollParents { get; set; } = null!;

    public MicroSet<QxrCollKid> CollKids { get; set; } = null!;

    public MicroSet<QxrObsParent> ObsParents { get; set; } = null!;

    public MicroSet<QxrObsKid> ObsKids { get; set; } = null!;

    public MicroSet<QxrWrapParent> WrapParents { get; set; } = null!;

    public MicroSet<QxrWrapKid> WrapKids { get; set; } = null!;

    public MicroSet<QxrArrParent> ArrParents { get; set; } = null!;

    public MicroSet<QxrArrKid> ArrKids { get; set; } = null!;

    public MicroSet<QxrGetOnlyParent> GetOnlyParents { get; set; } = null!;

    public MicroSet<QxrGetOnlyKid> GetOnlyKids { get; set; } = null!;
}

/// <summary>A read-only interface with no setter and no backing field (the getter returns another field).</summary>
public sealed class QxrUnloadableParent
{
    private readonly List<QxrUnloadableKid> _children = [];

    public int Id { get; set; }

    public IReadOnlyList<QxrUnloadableKid> Kids => _children;
}

public sealed class QxrUnloadableKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxrUnloadableParent? Parent { get; set; }
}

public sealed class QxrUnloadableDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<QxrUnloadableParent> Parents { get; set; } = null!;

    public MicroSet<QxrUnloadableKid> Kids { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<QxrUnloadableParent>().HasMany(p => p.Kids).WithOne(k => k.Parent).HasForeignKey(k => k.ParentId);
}

/// <summary>A mutable declared type with no setter and no backing field, left null.</summary>
public sealed class QxrNullMutableParent
{
    private readonly List<QxrNullMutableKid>? _children = null;

    public int Id { get; set; }

    public ICollection<QxrNullMutableKid> Kids => _children!;
}

public sealed class QxrNullMutableKid
{
    public int Id { get; set; }

    public int ParentId { get; set; }

    public QxrNullMutableParent? Parent { get; set; }
}

public sealed class QxrNullMutableDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<QxrNullMutableParent> Parents { get; set; } = null!;

    public MicroSet<QxrNullMutableKid> Kids { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<QxrNullMutableParent>().HasMany(p => p.Kids).WithOne(k => k.Parent).HasForeignKey(k => k.ParentId);
}
