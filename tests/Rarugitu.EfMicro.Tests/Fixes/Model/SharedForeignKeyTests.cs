using System.ComponentModel.DataAnnotations.Schema;
using static Rarugitu.EfMicro.Tests.Fixes.Model.ModelFixHelpers;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>S-4: a navigation never silently reuses a foreign key property another relationship already uses.</summary>
public class SharedForeignKeyTests
{
    [Fact]
    public void Second_navigation_to_the_same_principal_without_its_own_fk_is_an_error()
    {
        var message = ModelError(o => new MfSharedFkDb(o));

        Assert.Contains("navigation 'MfSharedFkOrder.Payer'", message);
        Assert.Contains("has no foreign key property", message);
        Assert.Contains("'PayerId'", message);
        Assert.DoesNotContain("navigation 'MfSharedFkOrder.MfSharedFkCustomer'", message);
    }

    [Fact]
    public void Declaration_order_does_not_decide_which_navigation_keeps_the_property()
    {
        var message = ModelError(o => new MfSharedFkReversedDb(o));

        Assert.Contains("navigation 'MfSharedFkReversedOrder.Payer'", message);
        Assert.DoesNotContain("navigation 'MfSharedFkReversedOrder.MfSharedFkCustomer'", message);
    }

    [Fact]
    public void Two_navigations_that_both_fall_back_to_the_principal_name_are_an_error()
    {
        var message = ModelError(o => new MfSharedFkFallbackDb(o));

        Assert.Contains("has no foreign key property", message);
    }

    [Fact]
    public void Each_navigation_with_its_own_fk_property_is_valid()
    {
        using var db = new MfOwnFkDb(Options());
        var order = db.Entity<MfOwnFkOrder>();

        Assert.Equal(["CustomerId"], order.FindNavigation("Customer")!.ForeignKey.Properties.Select(p => p.Name));
        Assert.Equal(["PayerId"], order.FindNavigation("Payer")!.ForeignKey.Properties.Select(p => p.Name));
    }

    [Fact]
    public void Explicitly_configured_foreign_keys_may_share_a_property()
    {
        using var db = new MfExplicitSharedFkDb(Options());
        var order = db.Entity<MfExplicitSharedFkOrder>();

        Assert.Equal(["CustomerId"], order.FindNavigation("Payer")!.ForeignKey.Properties.Select(p => p.Name));
    }
}

public class MfSharedFkCustomer
{
    public int Id { get; set; }
}

/// <summary>The repro's shape: the FK property matches both the first navigation's name and the principal's type name.</summary>
public class MfSharedFkOrder
{
    public int Id { get; set; }

    public int MfSharedFkCustomerId { get; set; }

    public MfSharedFkCustomer? MfSharedFkCustomer { get; set; }

    public MfSharedFkCustomer? Payer { get; set; }
}

public class MfSharedFkReversedOrder
{
    public int Id { get; set; }

    public MfSharedFkCustomer? Payer { get; set; }

    public int MfSharedFkCustomerId { get; set; }

    public MfSharedFkCustomer? MfSharedFkCustomer { get; set; }
}

public class MfSharedFkFallbackOrder
{
    public int Id { get; set; }

    public int MfSharedFkCustomerId { get; set; }

    public MfSharedFkCustomer? Buyer { get; set; }

    public MfSharedFkCustomer? Payer { get; set; }
}

public class MfOwnFkOrder
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public MfSharedFkCustomer? Customer { get; set; }

    public int? PayerId { get; set; }

    public MfSharedFkCustomer? Payer { get; set; }
}

public class MfExplicitSharedFkOrder
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public MfSharedFkCustomer? Customer { get; set; }

    [ForeignKey(nameof(CustomerId))]
    public MfSharedFkCustomer? Payer { get; set; }
}

public sealed class MfSharedFkDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfSharedFkOrder> Orders { get; set; } = null!;
}

public sealed class MfSharedFkReversedDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfSharedFkReversedOrder> Orders { get; set; } = null!;
}

public sealed class MfSharedFkFallbackDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfSharedFkFallbackOrder> Orders { get; set; } = null!;
}

public sealed class MfOwnFkDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfOwnFkOrder> Orders { get; set; } = null!;
}

public sealed class MfExplicitSharedFkDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfExplicitSharedFkOrder> Orders { get; set; } = null!;
}
