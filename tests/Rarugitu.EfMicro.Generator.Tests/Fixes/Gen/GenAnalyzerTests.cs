using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Rarugitu.EfMicro.Generator.Analyzers;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>Analyzer fixes: EFM1007 after a hand application (S-2), and the false positives of G-6.</summary>
public sealed class GenAnalyzerTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.ComponentModel.DataAnnotations;
        using System.ComponentModel.DataAnnotations.Schema;
        using System.Linq;
        using System.Threading.Tasks;
        using Rarugitu.EfMicro;

        """;

    private static readonly DiagnosticAnalyzer[] All = [new ModelAnalyzer(), new QueryAnalyzer(), new ConfigurationAnalyzer(), new ContextCoverageAnalyzer()];

    private static async Task<ImmutableArray<Diagnostic>> Analyze(string source) => await GeneratorHarness.AnalyzeAsync(Usings + source, All);

    private static async Task AssertIds(string source, params string[] expected)
    {
        var diagnostics = await Analyze(source);
        Assert.True(expected.SequenceEqual(diagnostics.Select(d => d.Id)), string.Join(Environment.NewLine, diagnostics.Select(d => d.ToString())));
    }

    private static string Context(string sets, string onModelCreating = "") => $$"""
        public sealed class Db : MicroContext
        {
            {{sets}}
            protected override void OnModelCreating(ModelBuilder modelBuilder)
            {
                {{onModelCreating}}
            }
        }
        """;

    // ------------------------------------------------------------------ EFM1007 (S-2)

    [Theory]
    [InlineData("public sealed class ItemConfiguration(string table) : IEntityTypeConfiguration<Item> { public void Configure(EntityTypeBuilder<Item> b) => b.ToTable(table); }", "modelBuilder.ApplyConfiguration(new ItemConfiguration(\"items\"));")]
    [InlineData("public sealed class ItemConfiguration(string table) : IEntityTypeConfiguration<Item> { public void Configure(EntityTypeBuilder<Item> b) => b.ToTable(table); }", "IEntityTypeConfiguration<Item> c = Make(); modelBuilder.ApplyConfiguration(c); } static ItemConfiguration Make() { return new(\"items\");")]
    [InlineData("public sealed class ItemConfiguration<T> : IEntityTypeConfiguration<Item> { public void Configure(EntityTypeBuilder<Item> b) { } }", "modelBuilder.ApplyConfiguration(new ItemConfiguration<int>());")]
    [InlineData("public static class Holder { private sealed class ItemConfiguration : IEntityTypeConfiguration<Item> { public void Configure(EntityTypeBuilder<Item> b) { } } public static void Apply(ModelBuilder b) => b.ApplyConfiguration(new ItemConfiguration()); }", "Holder.Apply(modelBuilder);")]
    public async Task EFM1007_not_reported_once_the_class_is_applied_by_hand(string configuration, string onModelCreating)
        => await AssertIds(Context("public MicroSet<Item> Items => Set<Item>();", onModelCreating) + "public class Item { public int Id { get; set; } }\n" + configuration);

    // ------------------------------------------------------------------ EFM1011 (S-2)

    [Fact]
    public async Task EFM1011_generic_context_with_a_type_parameter_set_names_the_configurations_it_cannot_apply()
    {
        var diagnostic = Assert.Single(await Analyze("""
            public class GenericDb<T> : MicroContext where T : class
            {
                public MicroSet<T> Items { get; set; } = null!;
                public MicroSet<Fixed> Fixed { get; set; } = null!;
            }
            public class Fixed { public int Id { get; set; } }
            public class Product { public int Id { get; set; } }
            public struct NotAnEntity { public int Id { get; set; } }
            public sealed class FixedConfiguration : IEntityTypeConfiguration<Fixed> { public void Configure(EntityTypeBuilder<Fixed> b) { } }
            public sealed class ProductConfiguration : IEntityTypeConfiguration<Product> { public void Configure(EntityTypeBuilder<Product> b) { } }
            """));
        Assert.Equal("EFM1011", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("'GenericDb<T>'", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.EndsWith("automatically: ProductConfiguration. Apply the ones it needs in OnModelCreating with modelBuilder.ApplyConfiguration(...).", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public class GenericDb<T> : MicroContext { public MicroSet<Product> Products { get; set; } = null!; }")]
    [InlineData("public class GenericDb<T> : MicroContext where T : class { public MicroSet<T> Items { get; set; } = null!; protected override void OnModelCreating(ModelBuilder b) => b.ApplyConfiguration(new ProductConfiguration()); }")]
    public async Task EFM1011_not_reported_when_every_configuration_is_applied(string context)
        => await AssertIds(context + """
            public class Product { public int Id { get; set; } }
            public sealed class ProductConfiguration : IEntityTypeConfiguration<Product> { public void Configure(EntityTypeBuilder<Product> b) { } }
            """);

    // ------------------------------------------------------------------ EFM1009 (G-1), EFM1007 for file-local classes

    [Fact]
    public async Task EFM1009_types_the_generator_cannot_name()
    {
        var diagnostics = await Analyze("""
            file sealed class NotesDb : MicroContext
            {
                public MicroSet<Note> Notes { get; set; } = null!;
                public MicroSet<Visible> Visibles { get; set; } = null!;
            }
            file class Note { public int Id { get; set; } }
            public sealed class HiddenDb : MicroContext
            {
                private MicroSet<Secret> Secrets { get; set; } = null!;
                private sealed class Secret { public int Id { get; set; } }
            }
            public class Visible { public int Id { get; set; } }
            """);
        Assert.Equal(["EFM1009", "EFM1009", "EFM1009"], diagnostics.Select(d => d.Id));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Info, d.Severity));
        var messages = diagnostics.Select(d => d.GetMessage()).ToList();
        Assert.Contains(messages, m => m.StartsWith("The context 'NotesDb' is file-local,", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("The type 'Note' is file-local,", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("The type 'HiddenDb.Secret' is a private or protected nested type,", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EFM1007_file_local_configuration_not_applied()
    {
        var diagnostic = Assert.Single(await Analyze(Context("public MicroSet<Item> Items => Set<Item>();") + """
            public class Item { public int Id { get; set; } }
            file sealed class ItemConfiguration : IEntityTypeConfiguration<Item> { public void Configure(EntityTypeBuilder<Item> b) { } }
            """));
        Assert.Equal("EFM1007", diagnostic.Id);
        Assert.Contains("file-local", diagnostic.GetMessage(), StringComparison.Ordinal);
    }
}
