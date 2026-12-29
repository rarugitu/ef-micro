using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Rarugitu.EfMicro.Internal;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>Generated accessors, constructors and names for shapes of valid C# that need care: the code compiles without warnings and maps what reflection maps.</summary>
public sealed class GenAccessorTests
{
    private const string Options = "protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql(\"Host=localhost\");";

    private static MicroContext Create(Assembly assembly, string name)
        => (MicroContext)Activator.CreateInstance(assembly.GetType(name, throwOnError: true)!, nonPublic: true)!;

    private static IEntityType Entity(MicroContext db, string name) => db.Model.EntityTypes.Single(e => e.ClrType.Name == name);

    private static void AssertRoundTrip(IEntityType entity, string property, object value)
    {
        var instance = entity.ConstructorBinding.CreateInstance([]);
        var accessor = entity.FindProperty(property)!.Accessor;
        accessor.SetValue(instance, value);
        Assert.Equal(value, accessor.GetValue(instance));
    }

    [Fact]
    public void A_read_only_property_over_a_field_of_a_more_specific_type_is_mapped()
    {
        var assembly = GeneratorHarness.CompileAndLoad($$"""
            using System.Collections.Generic;
            using System.Linq;
            using Rarugitu.EfMicro;

            namespace GenField
            {
                public class Player
                {
                    private int _score = 1;
                    private List<string> _tags = [];
                    protected string m_nick = "";
                    private int _large = 1;

                    public int Id { get; set; }

                    public int? Score => _score;

                    public IReadOnlyList<string> Tags => _tags;

                    public object Nick => m_nick;

                    public long Large => _large;

                    public int Count => _tags.Count + _large++;
                }

                public class PlayerDb : MicroContext
                {
                    public MicroSet<Player> Players { get; set; } = null!;
                    {{Options}}
                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        modelBuilder.Entity<Player>().Property(p => p.Tags).HasConversion(t => string.Join(',', t), t => t.Split(',', System.StringSplitOptions.None).ToList());
                        modelBuilder.Entity<Player>().Property(p => p.Nick).HasConversion(n => (string)n, n => n);
                    }
                }
            }
            """);

        using var db = Create(assembly, "GenField.PlayerDb");
        var player = Entity(db, "Player");
        Assert.Equal(["Id", "Nick", "Score", "Tags"], player.Properties.Select(p => p.Name).Order()); // an int field cannot hold every long
        AssertRoundTrip(player, "Score", 42);
        AssertRoundTrip(player, "Tags", new List<string> { "a", "b" });
        AssertRoundTrip(player, "Nick", "n");
    }

    [Theory]
    [InlineData("public new int Total() => 1;")]
    [InlineData("public static new int Total;")]
    [InlineData("public new class Total { }")]
    [InlineData("internal new string Total => \"x\";")]
    public void An_inherited_property_hidden_by_another_member_is_mapped(string hiding)
    {
        var assembly = GeneratorHarness.CompileAndLoad($$"""
            using Rarugitu.EfMicro;

            namespace GenHidden
            {
                public class Base { public int Id { get; set; } public int Total { get; set; } }

                public class Thing : Base { {{hiding}} }

                public class ThingDb : MicroContext
                {
                    public MicroSet<Thing> Things { get; set; } = null!;
                    {{Options}}
                }
            }
            """);

        using var db = Create(assembly, "GenHidden.ThingDb");
        var thing = Entity(db, "Thing");
        Assert.IsAssignableFrom<GeneratedPropertyAccessor>(thing.FindProperty("Total")!.Accessor);
        AssertRoundTrip(thing, "Total", 7);
    }

    [Fact]
    public void Flow_attributes_and_dynamic_parameters_compile_without_warnings()
    {
        var assembly = GeneratorHarness.CompileAndLoad($$"""
            using System.Diagnostics.CodeAnalysis;
            using Rarugitu.EfMicro;

            namespace GenFlow
            {
                public class Thing
                {
                    public Thing() { }

                    public Thing(dynamic source) => Id = source.Id;

                    public Thing(int id) => Id = id;

                    public int Id { get; set; }

                    [DisallowNull] public string? A { get; set; } = "";

                    [MaybeNull] public string B { get; set; } = "";

                    [AllowNull] public string C { get; set; } = "";

                    [NotNull] public string? D { get; set; } = "";
                }

                public class ThingDb : MicroContext
                {
                    public MicroSet<Thing> Things { get; set; } = null!;
                    {{Options}}
                }
            }
            """);

        using var db = Create(assembly, "GenFlow.ThingDb");
        var thing = Entity(db, "Thing");
        foreach (var name in new[] { "A", "B", "C", "D" })
        {
            AssertRoundTrip(thing, name, name);
        }
    }

    [Fact]
    public void An_assembly_that_sees_the_internals_of_another_one_can_generate_code_for_the_same_entity()
    {
        var test = "GenVisibleTests" + Guid.NewGuid().ToString("N");
        var (app, _) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation($$"""
            using Rarugitu.EfMicro;

            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("{{test}}")]

            namespace GenVisible
            {
                public class Doc { public int Id { get; set; } }

                public class AppDb : MicroContext { public MicroSet<Doc> Docs { get; set; } = null!; }
            }
            """));
        using var image = new MemoryStream();
        Assert.True(app.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);

        var (output, _) = GeneratorHarness.Run((CSharpCompilation)GeneratorHarness.CreateCompilation("""
            using Rarugitu.EfMicro;

            namespace GenVisibleTests
            {
                public class TestDb : GenVisible.AppDb;

                public class OwnDb : MicroContext { public MicroSet<GenVisible.Doc> Docs { get; set; } = null!; }
            }
            """).WithAssemblyName(test).AddReferences(MetadataReference.CreateFromImage(image.ToArray())));

        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Types_in_a_keyword_namespace_are_found_by_their_runtime_name()
    {
        var source = $$"""
            using Rarugitu.EfMicro;

            namespace GenKeyword.@event.@internal
            {
                public class Item { public int Id { get; set; } }

                public class ItemConfiguration : IEntityTypeConfiguration<Item>
                {
                    public void Configure(EntityTypeBuilder<Item> builder) => builder.ToTable("configured_items").HasQueryFilter(i => i.Id > 5);
                }

                public static class Host
                {
                    private class Hidden { public int Id { get; set; } }

                    private class HostDb : MicroContext
                    {
                        public MicroSet<Item> Items => Set<Item>();

                        public MicroSet<Hidden> Hiddens => Set<Hidden>();
                        {{Options}}
                    }
                }
            }
            """;
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(source));
        Assert.Contains(GeneratorHarness.Generated(result), s => s.SourceText.ToString().Contains("\"GenKeyword.event.internal.Host.Hidden\"", StringComparison.Ordinal)); // [DynamicDependency]

        using var db = Create(GeneratorHarness.CompileAndLoad(source), "GenKeyword.event.internal.Host+HostDb");
        Assert.Equal("configured_items", Entity(db, "Item").TableName);
        Assert.Single(Entity(db, "Item").QueryFilters);
    }
}
