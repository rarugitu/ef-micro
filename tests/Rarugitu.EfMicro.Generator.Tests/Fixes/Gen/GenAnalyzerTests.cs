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

    /// <summary>The analyzers read attributes where the model builder does: on base types and overridden properties.</summary>
    [Theory]
    [InlineData("[Keyless] public abstract class Base { public string Label { get; set; } = \"\"; } public class Item : Base { public int Total { get; set; } }", "")]
    [InlineData("[PrimaryKey(nameof(Code))] public abstract class Base { public int Code { get; set; } } public class Item : Base { public int Total { get; set; } }", "Code")]
    [InlineData("public abstract class Base { [Key] public virtual int Number { get; set; } } public class Item : Base { public override int Number { get; set; } }", "Number")]
    [InlineData("public abstract class Base { [NotMapped, ConcurrencyCheck] public virtual string Text { get; set; } = \"\"; } public class Item : Base { public int Id { get; set; } public override string Text { get; set; } = \"\"; }", "Id")]
    [InlineData("public abstract class Base { [Timestamp] public virtual byte[] Stamp { get; set; } = []; } public class Item : Base { public int Id { get; set; } [ConcurrencyCheck] public override byte[] Stamp { get; set; } = []; }", "Id")]
    public async Task Inherited_attributes_count(string entity, string key)
    {
        var source = $$"""
            public class Db : MicroContext
            {
                public MicroSet<Item> Items { get; set; } = null!;
                protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseSqlServer("Server=localhost");
            }
            """ + entity;
        await AssertIds(source);

        using var db = (MicroContext)Activator.CreateInstance(GeneratorHarness.CompileAndLoad(Usings + source).GetType("Db", throwOnError: true)!)!;
        Assert.Equal(key, string.Join(",", Assert.Single(db.Model.EntityTypes).PrimaryKey?.Properties.Select(p => p.Name) ?? []));
    }

    // ------------------------------------------------------------------ EFM1001 (G-6)

    private const string Thing = "public class Thing { public string Code { get; set; } = \"\"; }\npublic class Other { public string Code { get; set; } = \"\"; }\n";

    [Theory]
    [InlineData("public abstract class CodedConfiguration<T> : IEntityTypeConfiguration<T> where T : class { public virtual void Configure(EntityTypeBuilder<T> b) => b.HasKey(\"Code\"); }\npublic sealed class ThingConfiguration : CodedConfiguration<Thing> { }", "")]
    [InlineData("public static class Ext { public static EntityTypeBuilder<T> WithCodeKey<T>(this EntityTypeBuilder<T> b) where T : class { b.HasKey(\"Code\"); return b; } }", "modelBuilder.Entity<Thing>().WithCodeKey();")]
    [InlineData("public static class Helpers { public static void Key<T>(ModelBuilder mb) where T : class => mb.Entity<T>().HasKey(\"Code\"); }", "Helpers.Key<Thing>(modelBuilder);")]
    [InlineData("public static class Helpers { public static void Key<T>(ModelBuilder mb) where T : class => mb.Entity<T>().HasKey(\"Code\"); public static void Apply<TEntity>(ModelBuilder mb) where TEntity : class => Key<TEntity>(mb); }", "Helpers.Apply<Thing>(modelBuilder);")]
    public async Task EFM1001_follows_keys_set_through_generic_configurations_and_helpers(string helper, string onModelCreating)
    {
        // Thing gets its key through the generic code; Other does not and is still reported.
        var diagnostic = Assert.Single(await Analyze(Context("public MicroSet<Thing> Things => Set<Thing>(); public MicroSet<Other> Others => Set<Other>();", onModelCreating) + Thing + helper));
        Assert.Equal("EFM1001", diagnostic.Id);
        Assert.Contains("'Other'", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EFM1001_follows_a_generic_helper_passed_as_a_delegate()
    {
        var diagnostic = Assert.Single(await Analyze(Context("public MicroSet<Thing> Things => Set<Thing>(); public MicroSet<Other> Others => Set<Other>();", "Action<ModelBuilder> apply = Helpers.Key<Thing>; apply(modelBuilder);") + Thing
            + "public static class Helpers { public static void Key<T>(ModelBuilder mb) where T : class => mb.Entity<T>().HasKey(\"Code\"); }"));
        Assert.Contains("'Other'", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EFM1001_bails_out_when_a_generic_key_configuration_cannot_be_followed()
        => await AssertIds(Context("public MicroSet<Thing> Things => Set<Thing>(); public MicroSet<Other> Others => Set<Other>();", "typeof(Helpers).GetMethod(\"Key\")!.MakeGenericMethod(typeof(Thing)).Invoke(null, new object[] { modelBuilder });") + Thing
            + "public static class Helpers { public static void Key<T>(ModelBuilder mb) where T : class => mb.Entity<T>().HasKey(\"Code\"); }");

    // ------------------------------------------------------------------ EFM1003 (G-6)

    [Theory]
    [InlineData("public class Item { public int Id { get; set; } [ConcurrencyCheck] public DateTime Stamp { get; set; } }", "modelBuilder.Entity<Item>().Property(i => i.Stamp).ValueGeneratedOnAddOrUpdate();")]
    [InlineData("public class Item { public int Id { get; set; } [Timestamp] public uint Version { get; set; } }", "modelBuilder.Entity<Item>().Property(i => i.Version).IsConcurrencyToken();")]
    [InlineData("public class Item { public int Id { get; set; } [DatabaseGenerated(DatabaseGeneratedOption.Computed)] public DateTime Stamp { get; set; } }", "modelBuilder.Entity<Item>().Property(i => i.Stamp).IsConcurrencyToken();")]
    [InlineData("public class Item { public int Id { get; set; } public DateTime Stamp { get; set; } }", "modelBuilder.Entity<Item>().Property(i => i.Stamp).ValueGeneratedOnAddOrUpdate(); modelBuilder.Entity<Item>().Property(i => i.Stamp).IsConcurrencyToken();")]
    [InlineData("public class Item { public int Id { get; set; } public DateTime Stamp { get; set; } }", "var p = modelBuilder.Entity<Item>().Property(i => i.Stamp); p.IsConcurrencyToken(); p.ValueGeneratedOnAddOrUpdate();")]
    [InlineData("public class Item { public int Id { get; set; } [ConcurrencyCheck] public DateTime Stamp { get; set; } }", "var p = modelBuilder.Entity<Item>().Property(i => i.Stamp); p.ValueGeneratedOnAddOrUpdate();")]
    [InlineData("public class Item { public int Id { get; set; } public string Name { get; set; } = \"\"; }", "Token(modelBuilder.Entity<Item>().Property(i => i.Name)); } static void Token(PropertyBuilder<string> p) { p.IsConcurrencyToken();")]
    public async Task EFM1003_not_reported_for_generated_tokens_or_builders_it_cannot_follow(string entity, string onModelCreating)
        => await AssertIds(Context("public MicroSet<Item> Items => Set<Item>();", onModelCreating) + entity);

    [Fact]
    public async Task EFM1003_names_the_property_of_a_builder_held_in_a_variable()
    {
        var diagnostic = Assert.Single(await Analyze(Context("public MicroSet<Item> Items => Set<Item>();", "var p = modelBuilder.Entity<Item>().Property(i => i.Name); p.IsConcurrencyToken();")
            + "public class Item { public int Id { get; set; } public string Name { get; set; } = \"\"; }"));
        Assert.Equal("EFM1003", diagnostic.Id);
        Assert.Contains("'Item.Name'", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EFM1003_still_reported_for_a_business_column_another_property_is_generated_next_to()
        => await AssertIds(
            Context("public MicroSet<Item> Items => Set<Item>();", "modelBuilder.Entity<Item>().Property(i => i.Stamp).ValueGeneratedOnAddOrUpdate();")
            + "public class Item { public int Id { get; set; } public DateTime Stamp { get; set; } [ConcurrencyCheck] public string Name { get; set; } = \"\"; }",
            "EFM1003");

    // ------------------------------------------------------------------ EFM1004 (G-6)

    private const string IncludeModel = """
        public class Customer { public int Id { get; set; } public List<Order> Orders { get; set; } = []; public List<Note> Notes { get; set; } = []; }
        public class Order { public int Id { get; set; } public int CustomerId { get; set; } }
        public class Note { public int Id { get; set; } public int CustomerId { get; set; } }
        """;

    private static string Queries(string members) => Context("public MicroSet<Customer> Customers => Set<Customer>();") + IncludeModel + "public static class Queries\n{\n" + members + "\n}";

    [Theory]
    [InlineData("public static Task<List<Customer>> Run(Db db) => db.Customers.Include(c => c.Orders).Include(x => x.Orders).ToListAsync();")]
    [InlineData("public static Task<List<Customer>> Run(Db db) { var q = db.Customers.Include(c => c.Orders).Include(c => c.Notes); return q.AsSplitQuery().ToListAsync(); }")]
    [InlineData("public static IQueryable<Customer> WithEverything(Db db) => db.Customers.Include(c => c.Orders).Include(c => c.Notes);")]
    public async Task EFM1004_not_reported_for_one_path_or_a_query_composed_elsewhere(string members)
        => await AssertIds(Queries(members));

    [Theory]
    [InlineData("public static List<Customer> Run(Db db) => db.Customers.Include(c => c.Orders).Include(c => c.Notes).ToList();")]
    [InlineData("public static void Run(Db db) { foreach (var c in db.Customers.Include(c => c.Orders).Include(x => x.Notes)) { } }")]
    public async Task EFM1004_still_reported_when_the_query_runs_where_it_is_built(string members)
        => await AssertIds(Queries(members), "EFM1004");

    // ------------------------------------------------------------------ EFM1008 (G-6)

    [Fact]
    public async Task EFM1008_still_reported_when_the_fluent_pair_is_the_many_to_many()
    {
        var diagnostic = Assert.Single(await Analyze(
            Context(
                "public MicroSet<Team> Teams => Set<Team>(); public MicroSet<Player> Players => Set<Player>();",
                "modelBuilder.Entity<Team>().HasMany(t => t.Players).WithOne(); modelBuilder.Entity<Player>().HasOne<Team>().WithMany();") + """
            public class Team { public int Id { get; set; } public int? PlayerId { get; set; } public List<Player> Players { get; set; } = []; public List<Player> Members { get; set; } = []; }
            public class Player { public int Id { get; set; } public int? TeamId { get; set; } public List<Team> Teams { get; set; } = []; }
            """));
        Assert.Equal("EFM1008", diagnostic.Id);
        Assert.Contains("'Player.Teams' and 'Team.Members'", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EFM1008_not_reported_for_two_one_to_many_relationships_configured_with_HasMany_WithOne()
        => await AssertIds(
            Context(
                "public MicroSet<Team> Teams => Set<Team>(); public MicroSet<Player> Players => Set<Player>();",
                "modelBuilder.Entity<Team>().HasMany(t => t.Players).WithOne(); modelBuilder.Entity<Player>().HasMany(p => p.Teams).WithOne();") + """
            public class Team { public int Id { get; set; } public int? PlayerId { get; set; } public List<Player> Players { get; set; } = []; }
            public class Player { public int Id { get; set; } public int? TeamId { get; set; } public List<Team> Teams { get; set; } = []; }
            """);
}
