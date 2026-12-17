using Microsoft.CodeAnalysis;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>
/// G-2 and G-1, review round: the collection-elements file names only element types generated code can name, and
/// suppresses the experimental or obsolete diagnostics of the ones it names.
/// </summary>
public sealed class GenCollectionElementTests
{
    private const string Model = """
        using System.Collections.Generic;
        using Rarugitu.EfMicro;

        namespace GenG2R
        {
            public sealed class Order { public int Id { get; set; } public int CustomerId { get; set; } }
            public sealed class Customer { public int Id { get; set; } public List<Order> Orders { get; set; } = []; }
            public sealed class ShopDb : MicroContext { public MicroSet<Customer> Customers { get; set; } = null!; }
        }
        """;

    /// <summary>Runs the generator and returns the warnings and errors of the output, with the generated files they are in.</summary>
    private static (string Problems, string? Elements) Run(string source)
    {
        var (output, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(Model, source));
        var problems = output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning).ToList();
        var elements = GeneratorHarness.Generated(result).SingleOrDefault(s => s.HintName == "EfMicro.CollectionElements.g.cs").SourceText?.ToString();
        return (string.Join(Environment.NewLine, problems), elements);
    }

    [Fact]
    public void An_element_type_nested_in_a_generic_type_is_not_registered()
    {
        var (problems, elements) = Run("""
            using System.Linq;

            namespace GenG2R
            {
                public class Repo<T>
                {
                    public readonly record struct Row(int Id);

                    public object Query(ShopDb db) => db.Customers.Select(c => c.Orders.Select(o => new Row(o.Id)).ToList());
                }

                public readonly record struct Plain(int Id);

                public static class Queries
                {
                    public static object Query(ShopDb db) => db.Customers.Select(c => c.Orders.Select(o => new Plain(o.Id)).ToList());
                }
            }
            """);
        Assert.True(problems.Length == 0, problems + Environment.NewLine + elements);
        Assert.NotNull(elements);
        Assert.Contains("RegisterCollectionElement<global::GenG2R.Plain>", elements, StringComparison.Ordinal);
        Assert.DoesNotContain("Row", elements, StringComparison.Ordinal);
    }

    [Fact]
    public void An_experimental_element_type_is_registered_with_its_diagnostic_suppressed()
    {
        var (problems, elements) = Run("""
            #pragma warning disable APP900
            using System.Diagnostics.CodeAnalysis;
            using System.Linq;

            namespace GenG2R
            {
                [Experimental("APP900")]
                public enum Flag { A, B }

                public static class Queries
                {
                    public static object Query(ShopDb db) => db.Customers.Select(c => c.Orders.Select(o => o.Id > 0 ? Flag.A : Flag.B).ToList());

                    public static object Nullable(ShopDb db) => db.Customers.Select(c => c.Orders.Select(o => o.Id > 0 ? (Flag?)Flag.A : null).ToList());
                }
            }
            """);
        Assert.True(problems.Length == 0, problems + Environment.NewLine + elements);
        Assert.NotNull(elements);
        Assert.Contains("#pragma warning disable APP900", elements, StringComparison.Ordinal);
        Assert.Contains("RegisterCollectionElement<global::GenG2R.Flag>", elements, StringComparison.Ordinal);
    }

    [Fact]
    public void An_obsolete_element_type_is_registered_and_an_obsolete_error_one_is_skipped()
    {
        var (problems, elements) = Run("""
            #pragma warning disable CS0618, APP902
            using System;
            using System.Linq;

            namespace GenG2R
            {
                [Obsolete("old", DiagnosticId = "APP902")]
                public enum Old { A, B }

                [Obsolete("gone", true)]
                public enum Gone { A, B }

                public static class Queries
                {
                    public static object Query(ShopDb db) => db.Customers.Select(c => c.Orders.Select(o => o.Id > 0 ? Old.A : Old.B).ToList());

                    [Obsolete("uses Gone")] // an obsolete context may use the obsolete-as-error type
                    public static object Gone(ShopDb db) => db.Customers.Select(c => c.Orders.Select(o => o.Id > 0 ? GenG2R.Gone.A : GenG2R.Gone.B).ToList());
                }
            }
            """);
        Assert.True(problems.Length == 0, problems + Environment.NewLine + elements);
        Assert.NotNull(elements);
        Assert.Contains("#pragma warning disable APP902", elements, StringComparison.Ordinal);
        Assert.Contains("RegisterCollectionElement<global::GenG2R.Old>", elements, StringComparison.Ordinal);
        Assert.DoesNotContain("Gone", elements, StringComparison.Ordinal);
    }
}
