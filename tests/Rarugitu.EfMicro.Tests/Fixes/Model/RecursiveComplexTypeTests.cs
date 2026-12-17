using System.ComponentModel.DataAnnotations.Schema;
using static Rarugitu.EfMicro.Tests.Fixes.Model.ModelFixHelpers;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>M-7: a complex type that contains itself (directly or through another complex type) is a validation error.</summary>
public class RecursiveComplexTypeTests
{
    [Fact(Timeout = 10_000)]
    public async Task Directly_recursive_complex_type_is_an_error()
    {
        var message = await Task.Run(() => ModelError(o => new MfRecursiveDb(o)), TestContext.Current.CancellationToken);

        Assert.Contains("complex property 'MfTree.Root#MfNode.Child' contains its own type 'MfNode'", message);
        Assert.Contains("Complex types cannot be recursive", message);
    }

    [Fact(Timeout = 10_000)]
    public async Task Indirectly_recursive_complex_types_are_an_error()
    {
        var message = await Task.Run(() => ModelError(o => new MfIndirectRecursiveDb(o)), TestContext.Current.CancellationToken);

        Assert.Contains("contains its own type 'MfPing'", message);
        Assert.Contains("MfPing -> Pong -> Ping", message);
    }

    [Fact]
    public void Same_complex_type_twice_side_by_side_is_not_a_cycle()
    {
        using var db = new MfSideBySideDb(Options());
        var order = db.Entity<MfSideBySide>();

        Assert.NotNull(order.FindComplexProperty("Billing"));
        Assert.NotNull(order.FindComplexProperty("Shipping"));
    }
}

[ComplexType]
public class MfNode
{
    public string? A { get; set; }

    public MfNode? Child { get; set; }
}

public class MfTree
{
    public int Id { get; set; }

    public MfNode Root { get; set; } = new();
}

[ComplexType]
public class MfPing
{
    public string? P { get; set; }

    public MfPong? Pong { get; set; }
}

[ComplexType]
public class MfPong
{
    public string? Q { get; set; }

    public MfPing? Ping { get; set; }
}

public class MfPingHolder
{
    public int Id { get; set; }

    public MfPing Ping { get; set; } = new();
}

[ComplexType]
public class MfPostal
{
    public string? City { get; set; }
}

public class MfSideBySide
{
    public int Id { get; set; }

    public MfPostal Billing { get; set; } = new();

    public MfPostal Shipping { get; set; } = new();
}

public sealed class MfRecursiveDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfTree> Trees { get; set; } = null!;
}

public sealed class MfIndirectRecursiveDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfPingHolder> Holders { get; set; } = null!;
}

public sealed class MfSideBySideDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfSideBySide> Orders { get; set; } = null!;
}
