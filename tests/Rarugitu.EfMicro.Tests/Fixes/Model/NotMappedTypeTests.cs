using System.ComponentModel.DataAnnotations.Schema;
using static Rarugitu.EfMicro.Tests.Fixes.Model.ModelFixHelpers;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>M-5 (MAP-2): a class marked [NotMapped] is excluded from the model unless the Fluent API configures it.</summary>
public class NotMappedTypeTests
{
    [Fact]
    public void Navigations_to_a_not_mapped_class_are_ignored()
    {
        using var db = new MfNotMappedDb(Options());
        var order = db.Entity<MfNotMappedOrder>();

        Assert.Null(order.FindNavigation(nameof(MfNotMappedOrder.Audit)));
        Assert.Null(order.FindNavigation(nameof(MfNotMappedOrder.Audits)));
        Assert.Null(db.Model.FindEntityType(typeof(MfNotMappedAudit)));
    }

    [Fact]
    public void A_set_of_a_not_mapped_class_does_not_add_it()
    {
        using var db = new MfNotMappedDb(Options());

        Assert.Null(db.Model.FindEntityType(typeof(MfNotMappedScratch)));
    }

    [Fact]
    public void Complex_shaped_not_mapped_class_is_ignored()
    {
        using var db = new MfNotMappedDb(Options());

        Assert.Null(db.Entity<MfNotMappedOrder>().FindComplexProperty(nameof(MfNotMappedOrder.Shipping)));
    }

    [Fact]
    public void Fluent_configuration_wins_over_the_attribute()
    {
        using var db = new MfNotMappedConfiguredDb(Options());

        Assert.NotNull(db.Model.FindEntityType(typeof(MfNotMappedAudit)));
        Assert.NotNull(db.Entity<MfNotMappedOrder>().FindNavigation(nameof(MfNotMappedOrder.Audits)));
    }
}

[NotMapped]
public class MfNotMappedAudit
{
    public int Id { get; set; }

    public int MfNotMappedOrderId { get; set; }

    public string? Text { get; set; }
}

[NotMapped]
public class MfNotMappedScratch
{
    public int Id { get; set; }
}

[NotMapped]
[ComplexType]
public class MfNotMappedAddress
{
    public string? City { get; set; }
}

public class MfNotMappedOrder
{
    public int Id { get; set; }

    public int? MfNotMappedAuditId { get; set; }

    public MfNotMappedAudit? Audit { get; set; }

    public List<MfNotMappedAudit> Audits { get; set; } = [];

    public MfNotMappedAddress? Shipping { get; set; }
}

public sealed class MfNotMappedDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfNotMappedOrder> Orders { get; set; } = null!;

    public MicroSet<MfNotMappedScratch> Scratch { get; set; } = null!;
}

public sealed class MfNotMappedConfiguredDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfNotMappedOrder> Orders { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MfNotMappedAudit>();
        modelBuilder.Entity<MfNotMappedOrder>().HasMany(o => o.Audits).WithOne().HasForeignKey(a => a.MfNotMappedOrderId);
        modelBuilder.Entity<MfNotMappedOrder>().Ignore(o => o.Audit);
    }
}
