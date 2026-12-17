using System.Reflection;
using Microsoft.CodeAnalysis;
using Rarugitu.EfMicro.Generator.Analyzers;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>
/// S-2 and G-4, review round: only parameterless configuration classes are applied automatically, only those are
/// de-duplicated at run time, and a base context's OnModelCreating counts only when it runs.
/// </summary>
public sealed class GenConfigurationReviewTests
{
    private const string Domain = """
        using System.Collections.Generic;
        using Rarugitu.EfMicro;

        namespace GenS2R
        {
            public class Product { public int Id { get; set; } public string Name { get; set; } = ""; }

            public sealed class TableConfiguration : IEntityTypeConfiguration<Product>
            {
                private readonly string _table;
                public TableConfiguration() : this("products_default") { }
                public TableConfiguration(string table) => _table = table;
                public void Configure(EntityTypeBuilder<Product> builder) => builder.ToTable(_table);
            }

            public sealed class Tag<T>(string tag) : IEntityTypeConfiguration<T> where T : class
            {
                public static readonly List<string> Applied = [];
                public void Configure(EntityTypeBuilder<T> builder) => Applied.Add(tag);
            }
        }
        """;

    private const string Options = "protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql(\"Host=localhost\");";

    private static MicroContext Create(Assembly assembly, string name) => (MicroContext)Activator.CreateInstance(assembly.GetType(name, throwOnError: true)!)!;

    private static string Table(MicroContext db, string entity) => db.Model.GetEntityType(db.GetType().Assembly.GetType(entity, throwOnError: true)!).TableName;

    [Fact]
    public void A_class_with_a_constructor_with_parameters_is_not_applied_automatically()
    {
        // Applied by hand where the generator can't see it, with another argument: the hand application wins.
        var assembly = GeneratorHarness.CompileAndLoad(Domain, $$"""
            using System;
            using Rarugitu.EfMicro;

            namespace GenS2R
            {
                internal static class Hooks
                {
                    public static readonly Action<ModelBuilder> Apply = b => b.ApplyConfiguration(new TableConfiguration("products_custom"));
                }

                public sealed class HiddenDb : MicroContext
                {
                    public MicroSet<Product> Products { get; set; } = null!;
                    {{Options}}
                    protected override void OnModelCreating(ModelBuilder modelBuilder) => Hooks.Apply(modelBuilder);
                }

                public sealed class PlainDb : MicroContext
                {
                    public MicroSet<Product> Products { get; set; } = null!;
                    {{Options}}
                }
            }
            """);

        using (var hidden = Create(assembly, "GenS2R.HiddenDb"))
        {
            Assert.Equal("products_custom", Table(hidden, "GenS2R.Product"));
        }

        using (var plain = Create(assembly, "GenS2R.PlainDb"))
        {
            Assert.Equal("Products", Table(plain, "GenS2R.Product")); // the set name: not applied: the class is the application's to create
        }
    }

    [Fact]
    public void Every_application_made_by_the_user_runs_as_in_EF_Core()
    {
        var assembly = GeneratorHarness.CompileAndLoad(Domain, $$"""
            using Rarugitu.EfMicro;

            namespace GenS2R
            {
                public sealed class ProductDb : MicroContext
                {
                    public MicroSet<Product> Products { get; set; } = null!;
                    {{Options}}
                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        modelBuilder.ApplyConfiguration(new Tag<Product>("first"));
                        modelBuilder.ApplyConfiguration(new Tag<Product>("second"));
                        modelBuilder.ApplyConfiguration(new TableConfiguration("a"));
                        modelBuilder.ApplyConfiguration(new TableConfiguration("b"));
                    }
                }
            }
            """);

        using var db = Create(assembly, "GenS2R.ProductDb");
        Assert.Equal("b", Table(db, "GenS2R.Product"));
        var product = assembly.GetType("GenS2R.Product", throwOnError: true)!;
        var applied = (List<string>)assembly.GetType("GenS2R.Tag`1", throwOnError: true)!.MakeGenericType(product).GetField("Applied")!.GetValue(null)!;
        Assert.Equal(["first", "second"], applied);
    }

    [Fact]
    public void A_parameterless_class_applied_twice_by_the_user_runs_twice()
    {
        var assembly = GeneratorHarness.CompileAndLoad($$"""
            using Rarugitu.EfMicro;

            namespace GenS2R
            {
                public class Product { public int Id { get; set; } }

                public sealed class CountingConfiguration : IEntityTypeConfiguration<Product>
                {
                    public static int Calls;
                    public void Configure(EntityTypeBuilder<Product> builder) => Calls++;
                }

                public sealed class ProductDb : MicroContext
                {
                    public MicroSet<Product> Products { get; set; } = null!;
                    {{Options}}
                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        modelBuilder.ApplyConfiguration(new CountingConfiguration());
                        modelBuilder.ApplyConfiguration(new CountingConfiguration());
                    }
                }
            }
            """);

        using var db = Create(assembly, "GenS2R.ProductDb");
        _ = db.Model;
        Assert.Equal(2, (int)assembly.GetType("GenS2R.CountingConfiguration", throwOnError: true)!.GetField("Calls")!.GetValue(null)!);
    }

    [Fact]
    public void A_record_configuration_is_still_applied_automatically()
    {
        // A record's compiler-generated copy constructor is not "a constructor with parameters".
        var assembly = GeneratorHarness.CompileAndLoad($$"""
            using Rarugitu.EfMicro;

            namespace GenS2R
            {
                public class Product { public int Id { get; set; } }

                public sealed record ProductConfiguration : IEntityTypeConfiguration<Product>
                {
                    public void Configure(EntityTypeBuilder<Product> builder) => builder.ToTable("record_products");
                }

                public sealed class ProductDb : MicroContext
                {
                    public MicroSet<Product> Products { get; set; } = null!;
                    {{Options}}
                }
            }
            """);

        using var db = Create(assembly, "GenS2R.ProductDb");
        Assert.Equal("record_products", Table(db, "GenS2R.Product"));
    }

    [Theory]
    [InlineData("public sealed class ItemConfiguration : IEntityTypeConfiguration<Item> { public ItemConfiguration() { } public ItemConfiguration(string table) { } public void Configure(EntityTypeBuilder<Item> b) { } }")]
    [InlineData("public struct ItemConfiguration : IEntityTypeConfiguration<Item> { public ItemConfiguration(string table) { } public void Configure(EntityTypeBuilder<Item> b) { } }")]
    public async Task EFM1007_names_the_constructor_with_parameters_as_the_reason(string configuration)
    {
        var diagnostics = await GeneratorHarness.AnalyzeAsync(
            "using Rarugitu.EfMicro;\npublic sealed class Db : MicroContext { public MicroSet<Item> Items => Set<Item>(); }\npublic class Item { public int Id { get; set; } }\n" + configuration,
            new ConfigurationAnalyzer());
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("EFM1007", diagnostic.Id);
        Assert.Contains("is not applied automatically (it has a constructor with parameters", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    private const string BaseContext = """
        using Rarugitu.EfMicro;

        namespace GenS2R
        {
            public class Product { public int Id { get; set; } }

            public sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
            {
                public static int Calls;
                public void Configure(EntityTypeBuilder<Product> builder) { Calls++; builder.ToTable("products_cfg"); }
            }

            public class ShopDb : MicroContext
            {
                public MicroSet<Product> Products { get; set; } = null!;
                protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
                protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new ProductConfiguration());
            }
        }
        """;

    [Theory]
    [InlineData("protected override void OnModelCreating(ModelBuilder modelBuilder) { }")]
    [InlineData("protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Product>();")]
    public void A_base_context_hand_application_does_not_count_when_the_override_skips_base(string body)
    {
        var assembly = GeneratorHarness.CompileAndLoad(BaseContext, $$"""
            using Rarugitu.EfMicro;

            namespace GenS2R
            {
                public sealed class ReportingDb : ShopDb
                {
                    {{body}}
                }
            }
            """);

        using var db = Create(assembly, "GenS2R.ReportingDb");
        Assert.Equal("products_cfg", Table(db, "GenS2R.Product"));
        Assert.Equal(1, (int)assembly.GetType("GenS2R.ProductConfiguration", throwOnError: true)!.GetField("Calls")!.GetValue(null)!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("protected override void OnModelCreating(ModelBuilder modelBuilder) { base.OnModelCreating(modelBuilder); modelBuilder.Entity<Product>(); }")]
    public void A_base_context_hand_application_counts_when_it_runs(string body)
    {
        var assembly = GeneratorHarness.CompileAndLoad(BaseContext, $$"""
            using Rarugitu.EfMicro;

            namespace GenS2R
            {
                public sealed class ReportingDb : ShopDb
                {
                    {{body}}
                }
            }
            """);

        using var db = Create(assembly, "GenS2R.ReportingDb");
        Assert.Equal("products_cfg", Table(db, "GenS2R.Product"));
        Assert.Equal(1, (int)assembly.GetType("GenS2R.ProductConfiguration", throwOnError: true)!.GetField("Calls")!.GetValue(null)!);
    }
}
