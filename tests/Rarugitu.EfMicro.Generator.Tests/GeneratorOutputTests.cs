using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Rarugitu.EfMicro.Generator.Tests;

/// <summary>Generated source snapshots, determinism, incrementality and robustness on incomplete code.</summary>
public sealed class GeneratorOutputTests
{
    private static string Render(GeneratorDriverRunResult result)
    {
        var builder = new StringBuilder();
        foreach (var source in GeneratorHarness.Generated(result))
        {
            builder.Append("//// ").Append(source.HintName).Append('\n').Append(source.SourceText.ToString()).Append('\n');
        }

        // The GeneratedCode stamp is the package version, which changes with every commit (G-8).
        return builder.ToString().Replace(
            $"GeneratedCode(\"Rarugitu.EfMicro.Generator\", \"{SourceEmitter.GeneratorVersion}\")",
            "GeneratedCode(\"Rarugitu.EfMicro.Generator\", \"{version}\")",
            StringComparison.Ordinal);
    }

    [Fact]
    public void Generated_code_matches_snapshot()
    {
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(TestSources.Domain, TestSources.Contexts));
        Snapshot.Match("ShopModel", Render(result));
    }

    [Fact]
    public void Simple_context_matches_snapshot()
    {
        const string source = """
            using Rarugitu.EfMicro;

            namespace Blog
            {
                public sealed class BlogDb(MicroContextOptions<BlogDb> options) : MicroContext(options)
                {
                    public MicroSet<Post> Posts => Set<Post>();
                }

                public class Post
                {
                    public int Id { get; set; }

                    public string Title { get; set; } = "";

                    public string? Body { get; set; }
                }
            }
            """;
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(source));
        Snapshot.Match("SimpleContext", Render(result));
    }

    [Fact]
    public void Output_is_deterministic()
    {
        var first = Render(GeneratorHarness.Run(GeneratorHarness.CreateCompilation(TestSources.Domain, TestSources.Contexts)).Result);
        var second = Render(GeneratorHarness.Run(GeneratorHarness.CreateCompilation(TestSources.Contexts, TestSources.Domain)).Result);
        Assert.Equal(first, second);
    }

    [Fact]
    public void No_output_without_a_context()
    {
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(TestSources.Domain));
        Assert.Empty(GeneratorHarness.Generated(result));
    }

    [Fact]
    public void Abstract_and_generic_contexts_are_not_registered()
    {
        const string source = """
            using Rarugitu.EfMicro;
            public abstract class BaseDb : MicroContext { public MicroSet<Item> Items { get; set; } = null!; }
            public class GenericDb<T> : MicroContext { public MicroSet<Item> Items { get; set; } = null!; }
            public class Item { public int Id { get; set; } }
            """;
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(source));

        // The generic context's reachable types still get generated code (S-2); neither context is registered.
        Assert.Equal(
            ["EfMicro.Entities.g.cs", "EfMicro.Entity.Item"],
            GeneratorHarness.Generated(result).Select(s => s.HintName.StartsWith("EfMicro.Entity.", StringComparison.Ordinal) ? s.HintName[..s.HintName.LastIndexOf('_')] : s.HintName));
    }

    [Fact]
    public void Inaccessible_types_fall_back_to_reflection_and_still_compile()
    {
        const string source = """
            using Rarugitu.EfMicro;
            public sealed class HiddenDb : MicroContext
            {
                private MicroSet<Secret> Secrets { get; set; } = null!;
                public MicroSet<Visible> Visibles { get; set; } = null!;
                protected override void OnConfiguring(MicroContextOptionsBuilder o) => o.UseNpgsql("Host=localhost");
                private sealed class Secret { public int Id { get; set; } }
            }
            public class Visible { public int Id { get; set; } }
            """;
        var assembly = GeneratorHarness.CompileAndLoad(source);
        using var db = (MicroContext)Activator.CreateInstance(assembly.GetType("HiddenDb")!)!;
        Assert.Equal(2, db.Model.EntityTypes.Count); // reflection fallback for the context, generated info for Visible

        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(source));
        var hints = GeneratorHarness.Generated(result).Select(s => s.HintName).ToList();
        Assert.DoesNotContain(hints, h => h.StartsWith("EfMicro.Context.", StringComparison.Ordinal));
        Assert.Contains(GeneratorHarness.Generated(result), s => s.SourceText.ToString().Contains("\"HiddenDb.Secret\"", StringComparison.Ordinal)); // '+' gives IL2036 (G-3)
    }

    [Fact]
    public void Operators_of_struct_member_types_are_preserved_for_expression_trees()
    {
        const string source = """
            using Rarugitu.EfMicro;
            public readonly record struct OrderId(int Value);
            public struct Money { public decimal Amount { get; set; } public static Money operator +(Money a, Money b) => new() { Amount = a.Amount + b.Amount }; }
            public sealed class Order { public OrderId Id { get; set; } public Money Total { get; set; } public System.Guid Reference { get; set; } }
            public sealed class Db : MicroContext { public MicroSet<Order> Orders { get; set; } = null!; }
            """;
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(source));
        var entity = GeneratorHarness.Generated(result).Single(s => s.HintName.StartsWith("EfMicro.Entity.Order_", StringComparison.Ordinal)).SourceText.ToString();

        Assert.Contains("DynamicDependency(\"op_Equality\", typeof(global::OrderId))", entity, StringComparison.Ordinal);
        Assert.Contains("DynamicDependency(\"op_Inequality\", typeof(global::OrderId))", entity, StringComparison.Ordinal);
        Assert.Contains("DynamicDependency(\"op_Addition\", typeof(global::Money))", entity, StringComparison.Ordinal);
        Assert.DoesNotContain("typeof(global::System.Guid))", entity, StringComparison.Ordinal); // BCL operators are kept by the core
    }

    [Fact]
    public void Unrelated_edits_reuse_cached_output()
    {
        var compilation = GeneratorHarness.CreateCompilation(TestSources.Domain, TestSources.Contexts);
        var driver = GeneratorHarness.CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);

        var domain = compilation.SyntaxTrees.First();
        var edited = domain.WithChangedText(domain.GetText(TestContext.Current.CancellationToken).Replace(
            TestSources.Domain.IndexOf("Id = id;", StringComparison.Ordinal), "Id = id;".Length, "Id = id + 0;"));
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(domain, edited), TestContext.Current.CancellationToken);

        var outputs = driver.GetRunResult().Results.Single().TrackedOutputSteps.SelectMany(s => s.Value).SelectMany(s => s.Outputs).ToList();
        Assert.NotEmpty(outputs);
        Assert.All(outputs, o => Assert.True(o.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, o.Reason.ToString()));
    }

    [Fact]
    public void Model_changes_regenerate_the_affected_entity()
    {
        var compilation = GeneratorHarness.CreateCompilation(TestSources.Domain, TestSources.Contexts);
        var driver = GeneratorHarness.CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var domain = compilation.SyntaxTrees.First();
        var position = TestSources.Domain.IndexOf("public string? Email", StringComparison.Ordinal);
        var edited = domain.WithChangedText(domain.GetText(TestContext.Current.CancellationToken).Replace(position, 0, "public string? Phone { get; set; }\n"));
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(domain, edited), TestContext.Current.CancellationToken);

        var customer = GeneratorHarness.Generated(driver.GetRunResult()).Single(s => s.HintName.Contains("Shop_Domain_Customer_", StringComparison.Ordinal));
        Assert.Contains("\"Phone\"", customer.SourceText.ToString(), StringComparison.Ordinal);
    }

    public static TheoryData<string> BrokenSources => new()
    {
        "using Rarugitu.EfMicro; public class Db : MicroContext { public MicroSet<Missing> Items { get; set; } }",
        "using Rarugitu.EfMicro; public class Db : MicroContext { public MicroSet<Item> Items { get; set; } } public class Item { public int Id { get; set; } public Unknown Other { get; set; } public int X { get; set",
        "using Rarugitu.EfMicro; public class Db : MicroContext { public MicroSet<",
        "using Rarugitu.EfMicro; public class Db : MicroContext { public MicroSet<Item> Items => Set<Item>( } public class Item(int id, Missing m) { public int Id => id; }",
        "using Rarugitu.EfMicro; public class Db : MissingBase { public MicroSet<Item> Items { get; set; } } public class Item { }",
        "using Rarugitu.EfMicro; public class Db : MicroContext { public MicroSet<Item> Items { get; set; } } public class Item { public Item(ref int x) { } public List<Missing> Xs { get; set; } }",
        "using Rarugitu.EfMicro; class Cfg : IEntityTypeConfiguration<Missing> { } class Cfg2 : IEntityTypeConfiguration<",
        "public class : MicroContext { }",
    };

    [Theory]
    [MemberData(nameof(BrokenSources))]
    public void Incomplete_code_does_not_crash_the_generator(string source)
    {
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(source));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Every_prefix_of_a_model_is_handled()
    {
        var source = TestSources.Contexts + "\n" + TestSources.Domain;
        for (var length = 0; length < source.Length; length += 23)
        {
            var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(source[..length]));
            Assert.Empty(result.Diagnostics);
        }
    }
}
