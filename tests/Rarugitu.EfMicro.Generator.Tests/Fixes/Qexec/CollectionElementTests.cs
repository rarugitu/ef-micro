namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Qexec;

/// <summary>
/// G-2: the generator registers the value types that query expressions may project into collections, so NativeAOT has
/// the collection code for them (it cannot create <c>List&lt;T&gt;</c> for a value type at run time).
/// </summary>
public sealed class CollectionElementTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Linq.Expressions;
        using Rarugitu.EfMicro;

        namespace Shop
        {
            public enum Status { Open, Closed }

            public readonly record struct Money(decimal Amount);

            public sealed class Order
            {
                public int Id { get; set; }
                public int CustomerId { get; set; }
                public Status Status { get; set; }
                public short Small { get; set; }
                public long? Big { get; set; }
                public DateOnly Day { get; set; }
                public Money Price { get; set; }
                public string Name { get; set; } = "";
            }

            public sealed class Customer
            {
                public int Id { get; set; }
                public List<Order> Orders { get; set; } = [];
            }

            public sealed class ShopDb : MicroContext
            {
                public MicroSet<Customer> Customers { get; set; } = null!;

                public MicroSet<Order> Orders { get; set; } = null!;

                private enum Hidden { A }

                public void Queries()
                {
                    _ = Customers.Select(c => c.Orders.Select(o => o.Status).ToList());
                    _ = Customers.Select(c => c.Orders.Select(o => (Status?)o.Status).ToList());
                    _ = Customers.Select(c => c.Orders.Select(o => (TimeSpan?)null).ToList());
                    _ = Customers.Select(c => new { c.Id, Smalls = c.Orders.Select(o => o.Small).ToHashSet() });
                    _ = from c in Customers select (from o in c.Orders select o.Big).ToList();
                    Expression<Func<Customer, IEnumerable<DateOnly>>> days = c => c.Orders.Where(o => o.Id > 0).Select(o => o.Day);
                    _ = Customers.Select(days);
                    _ = Customers.Select(c => Orders.Where(o => o.CustomerId == c.Id).Select(o => o.Price).ToList());
                    _ = Customers.Select(c => c.Orders.Select(o => o.Name).ToList());
                    _ = Customers.Select(c => c.Orders.Select(o => Hidden.A).ToList());
                    _ = new List<Order>().Select(o => o.Id).ToList();
                    Func<Customer, List<decimal>> notAnExpression = c => c.Orders.Select(o => o.Price.Amount).ToList();
                }

                public IQueryable<List<T>> Generic<T>(Expression<Func<Order, T>> selector) where T : struct
                    => Customers.Select(c => c.Orders.AsQueryable().Select(selector).ToList());
            }
        }
        """;

    private static string Generated()
    {
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(Source));
        return GeneratorHarness.Generated(result).Single(s => s.HintName == "EfMicro.CollectionElements.g.cs").SourceText.ToString();
    }

    [Fact]
    public void Value_types_projected_into_collections_are_registered()
    {
        var generated = Generated();
        foreach (var type in new[] { "global::Shop.Status", "global::Shop.Money", "global::Shop.Status?" })
        {
            Assert.Contains($"GeneratedCodeRegistry.RegisterCollectionElement<{type}>();", generated, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Common_value_types_compiled_into_the_runtime_are_not_registered()
    {
        var generated = Generated();
        foreach (var type in new[] { "short", "long?", "global::System.DateOnly", "global::System.TimeSpan?" })
        {
            Assert.DoesNotContain($"<{type}>", generated, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Reference_inaccessible_generic_and_non_query_element_types_are_not_registered()
    {
        var generated = Generated();
        Assert.DoesNotContain("<string>", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("<char>", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Hidden", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("<T>", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("<decimal>", generated, StringComparison.Ordinal); // only in a delegate lambda
        Assert.DoesNotContain("Order>", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void Registrations_compile_and_run()
        => GeneratorHarness.CompileAndLoad(Source);

    [Fact]
    public void Value_types_projected_into_arrays_are_registered()
    {
        // ToArray() in a projection (Q-14) is filled as a List<T> and copied to T[]: the same registration covers both.
        const string source = """
            using System.Collections.Generic;
            using System.Linq;
            using Rarugitu.EfMicro;
            public enum Kind { A, B }
            public readonly record struct Point(int X);
            public sealed class Item { public int Id { get; set; } public int OwnerId { get; set; } public Kind Kind { get; set; } }
            public sealed class Owner { public int Id { get; set; } public List<Item> Items { get; set; } = []; }
            public sealed class Db : MicroContext
            {
                public MicroSet<Owner> Owners { get; set; } = null!;
                public object Kinds() => Owners.Select(o => new { o.Id, Kinds = o.Items.Select(i => i.Kind).ToArray() });
                public object Points() => Owners.Select(o => o.Items.Select(i => new Point(i.Id)).ToArray());
            }
            """;
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(source));
        var generated = GeneratorHarness.Generated(result).Single(s => s.HintName == "EfMicro.CollectionElements.g.cs").SourceText.ToString();

        Assert.Contains("GeneratedCodeRegistry.RegisterCollectionElement<global::Kind>();", generated, StringComparison.Ordinal);
        Assert.Contains("GeneratedCodeRegistry.RegisterCollectionElement<global::Point>();", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void No_output_without_value_type_collections()
    {
        const string source = """
            using System.Linq;
            using Rarugitu.EfMicro;
            public sealed class Item { public int Id { get; set; } public string Name { get; set; } = ""; }
            public sealed class Db : MicroContext
            {
                public MicroSet<Item> Items { get; set; } = null!;
                public object Query() => Items.Where(i => i.Id > 0).Select(i => i.Name);
            }
            """;
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(source));
        Assert.DoesNotContain(GeneratorHarness.Generated(result), s => s.HintName == "EfMicro.CollectionElements.g.cs");
    }
}
