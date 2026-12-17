using System.ComponentModel.DataAnnotations.Schema;
using static Rarugitu.EfMicro.Tests.Fixes.Model.ModelFixHelpers;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>
/// M-3 (reflection path): get-only properties with no setter, no backing field and no constructor parameter are not
/// mapped by convention, as in EF Core.
/// </summary>
public class ComputedPropertyTests
{
    [Fact]
    public void Computed_property_is_ignored()
    {
        using var db = new MfComputedDb(Options(postgres: true));
        var person = db.Entity<MfPerson>();

        Assert.Null(person.FindProperty(nameof(MfPerson.FullName)));
        Assert.Equal(["Id", "First", "Last"], person.ColumnProperties.Select(p => p.Name));
        Assert.DoesNotContain("FullName", db.People.ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Get_only_property_bound_to_a_constructor_parameter_is_mapped()
    {
        using var db = new MfComputedDb(Options(postgres: true));
        var point = db.Entity<MfPoint>();

        Assert.NotNull(point.FindProperty(nameof(MfPoint.X)));
        Assert.Contains(point.ConstructorBinding.Parameters, p => p.Property?.Name == nameof(MfPoint.X));
    }

    [Fact]
    public void Conventional_field_of_another_type_is_not_a_backing_field()
    {
        using var db = new MfComputedDb(Options(postgres: true));

        Assert.Null(db.Entity<MfTagged>().FindProperty(nameof(MfTagged.Tags)));
    }

    [Fact]
    public void Computed_complex_property_and_new_property_hiding_a_settable_one_are_ignored()
    {
        using var db = new MfComputedDb(Options(postgres: true));

        Assert.Null(db.Entity<MfPriced>().FindComplexProperty(nameof(MfPriced.Total)));
        Assert.Null(db.Entity<MfHidingInvoice>().FindProperty(nameof(MfHidingInvoice.Label)));
    }

    [Fact]
    public void Explicitly_configured_computed_property_still_needs_a_constructor_parameter()
    {
        var message = ModelError(o => new MfExplicitComputedDb(o));

        Assert.Contains("No usable constructor was found for 'MfPerson'", message);
        Assert.Contains("FullName", message);
    }
}

public class MfPerson
{
    public int Id { get; set; }

    public string First { get; set; } = "";

    public string Last { get; set; } = "";

    public string FullName => First + " " + Last;
}

public class MfPoint(int id, int x)
{
    private readonly int _storage = x;

    public int Id { get; } = id;

    public int X => _storage;
}

public class MfTagged
{
    private readonly List<string> _tags = [];

    public int Id { get; set; }

    public int Tags => _tags.Count;
}

[ComplexType]
public class MfMoney
{
    public decimal Amount { get; set; }

    public string Currency { get; set; } = "";
}

public class MfPriced
{
    public int Id { get; set; }

    public decimal Net { get; set; }

    public MfMoney Total => new() { Amount = Net * 1.23m, Currency = "PLN" };
}

public class MfHidingBase
{
    public string? Label { get; set; }
}

public class MfHidingInvoice : MfHidingBase
{
    public int Id { get; set; }

    public new string Label => "fixed";
}

public sealed class MfComputedDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfPerson> People { get; set; } = null!;

    public MicroSet<MfPoint> Points { get; set; } = null!;

    public MicroSet<MfTagged> Tagged { get; set; } = null!;

    public MicroSet<MfPriced> Priced { get; set; } = null!;

    public MicroSet<MfHidingInvoice> Hiding { get; set; } = null!;
}

public sealed class MfExplicitComputedDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfPerson> People { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<MfPerson>().Property(p => p.FullName);
}
