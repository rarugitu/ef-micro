using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>
/// G-1, review round: generated code suppresses the experimental diagnostics of the base types it names, and does not use
/// an <c>[Obsolete(error: true)]</c> set property directly.
/// </summary>
public sealed class GenSuppressionReviewTests
{
    private static string Problems(params string[] sources)
    {
        var (output, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(sources));
        var problems = output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning).ToList();
        var text = string.Join(Environment.NewLine, problems);
        foreach (var generated in GeneratorHarness.Generated(result))
        {
            if (problems.Any(p => p.Location.SourceTree?.FilePath.EndsWith(generated.HintName, StringComparison.Ordinal) == true))
            {
                text += Environment.NewLine + "---- " + generated.HintName + Environment.NewLine + generated.SourceText;
            }
        }

        return text;
    }

    [Fact]
    public void Experimental_base_class_of_an_entity_is_suppressed_where_its_accessors_name_it()
    {
        var text = Problems("""
            #pragma warning disable APP901
            using System.Diagnostics.CodeAnalysis;
            using Rarugitu.EfMicro;

            namespace GenG1R
            {
                [Experimental("APP901")]
                public abstract class EntityBase { public int Id { get; private set; } }

                public sealed class Order : EntityBase { public string Name { get; set; } = ""; }

                public sealed class ShopDb : MicroContext { public MicroSet<Order> Orders { get; set; } = null!; }
            }
            """);
        Assert.True(text.Length == 0, text);
    }

    [Fact]
    public void Experimental_constraint_type_of_a_generic_base_class_is_suppressed()
    {
        var text = Problems("""
            #pragma warning disable APP903
            using System;
            using System.Diagnostics.CodeAnalysis;
            using Rarugitu.EfMicro;

            namespace GenG1R
            {
                [Experimental("APP903")]
                public interface IKey { }

                public readonly record struct OrderKey(int Value) : IKey;

                public abstract class EntityBase<TKey> where TKey : struct, IKey { public TKey Id { get; private set; } }

                public sealed class Order : EntityBase<OrderKey> { public string Name { get; set; } = ""; }

                public sealed class ShopDb : MicroContext
                {
                    public MicroSet<Order> Orders { get; set; } = null!;

                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                        => modelBuilder.Entity<Order>().Property(o => o.Id).HasConversion(k => k.Value, v => new OrderKey(v));
                }
            }
            """);
        Assert.True(text.Length == 0, text);
    }

    [Fact]
    public void Experimental_base_context_is_suppressed_where_set_accessors_name_it()
    {
        var text = Problems("""
            #pragma warning disable APP904
            using System.Diagnostics.CodeAnalysis;
            using Rarugitu.EfMicro;

            namespace GenG1R
            {
                public sealed class Order { public int Id { get; set; } }

                [Experimental("APP904")]
                public abstract class ShopBase : MicroContext { public MicroSet<Order> Orders { get; private set; } = null!; }

                public sealed class ShopDb : ShopBase { }
            }
            """);
        Assert.True(text.Length == 0, text);
    }

    [Theory]
    [InlineData("private MicroSet<Legacy>? _legacy; [Obsolete(\"Use Orders\", true)] public MicroSet<Legacy> Legacies { get => _legacy!; set => _legacy = value; }")]
    [InlineData("private MicroSet<Legacy>? _legacy; public MicroSet<Legacy> Legacies { get => _legacy!; [Obsolete(\"Use Orders\", true)] set => _legacy = value; }")]
    [InlineData("[Obsolete(\"Use Orders\", true)] public MicroSet<Legacy> Legacies { get; set; } = null!;")]
    public void Obsolete_error_set_property_is_initialized_without_naming_it(string member)
    {
        var source = $$"""
            using System;
            using Rarugitu.EfMicro;

            namespace GenG1R
            {
                public sealed class Order { public int Id { get; set; } }
                public sealed class Legacy { public int Id { get; set; } }

                public sealed class ShopDb : MicroContext
                {
                    public MicroSet<Order> Orders { get; set; } = null!;

                    {{member}}

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
                }
            }
            """;
        var text = Problems(source);
        Assert.True(text.Length == 0, text);

        var assembly = GeneratorHarness.CompileAndLoad(source);
        using var db = (MicroContext)Activator.CreateInstance(assembly.GetType("GenG1R.ShopDb", throwOnError: true)!)!;
        var legacies = db.GetType().GetProperty("Legacies")!.GetValue(db);
        Assert.NotNull(legacies);
    }
}
