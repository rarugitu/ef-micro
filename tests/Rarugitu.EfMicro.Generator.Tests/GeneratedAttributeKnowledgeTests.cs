using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Generator.Tests;

/// <summary>
/// Generated code tells the model builder which types and members declare no attributes, so it skips looking for mapping
/// attributes by reflection (cold start, PRD §9). The generator vouches only for what it compiled: anything that could
/// carry an attribute the runtime reads (an overridden or hidden declaration, a base type, a backing field, a declaration
/// from another assembly) keeps the reflection lookup.
/// </summary>
public sealed partial class GeneratedAttributeKnowledgeTests
{
    private const string Source = """
        using System.ComponentModel.DataAnnotations;
        using System.ComponentModel.DataAnnotations.Schema;
        using Rarugitu.EfMicro;

        namespace GenAttr
        {
            [Table("bases")]
            public abstract class TableBase
            {
                public int Id { get; set; }
            }

            public abstract class NamedBase : TableBase
            {
                [Column("base_name")]
                public virtual string Name { get; set; } = "";

                [MaxLength(10)]
                public string Code { get; set; } = "";
            }

            public class Thing : NamedBase
            {
                public override string Name { get; set; } = "";

                public string Plain { get; set; } = "";

                [field: Column("tag_field")]
                public string Tag { get; } = "";

                [Column("own_column")]
                public string Own { get; set; } = "";
            }

            public class Plain
            {
                public int Id { get; set; }

                public string Text { get; set; } = "";
            }

            public class Hider : Plain
            {
                [Column("hidden_column")]
                public string Note { get; set; } = "";
            }

            public class Hiding : Hider
            {
                public new string Note { get; set; } = "";
            }

            public class ThingDb : MicroContext
            {
                public MicroSet<Thing> Things { get; set; } = null!;

                public MicroSet<Plain> Plains { get; set; } = null!;

                public MicroSet<Hiding> Hidings { get; set; } = null!;

                protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
            }
        }
        """;

    [Fact]
    public void Only_attribute_free_declarations_from_this_compilation_are_vouched_for()
    {
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(Source));

        var thing = Registration(result, "GenAttr.Thing");
        Assert.DoesNotContain("DeclaresNoAttributes", thing.Flags, StringComparison.Ordinal); // [Table] on a base type
        Assert.True(Vouched(thing.Members["Plain"]));
        Assert.True(Vouched(thing.Members["Id"]));
        Assert.False(Vouched(thing.Members["Name"])); // the declaration it overrides has [Column]
        Assert.False(Vouched(thing.Members["Code"])); // inherited with [MaxLength]
        Assert.False(Vouched(thing.Members["Tag"])); // no setter: the backing field's attributes count
        Assert.False(Vouched(thing.Members["Own"]));

        var plain = Registration(result, "GenAttr.Plain");
        Assert.Contains("DeclaresNoAttributes", plain.Flags, StringComparison.Ordinal);
        Assert.All(plain.Members.Values, flags => Assert.True(Vouched(flags)));

        var hiding = Registration(result, "GenAttr.Hiding");
        Assert.Contains("DeclaresNoAttributes", hiding.Flags, StringComparison.Ordinal);
        Assert.False(Vouched(hiding.Members["Note"])); // the hidden declaration has [Column]
        Assert.True(Vouched(hiding.Members["Text"]));
    }

    [Fact]
    public void Attributes_the_runtime_reads_through_inheritance_and_backing_fields_still_apply()
    {
        var assembly = GeneratorHarness.CompileAndLoad(Source);
        using var db = (MicroContext)Activator.CreateInstance(assembly.GetType("GenAttr.ThingDb", throwOnError: true)!)!;

        var thing = db.Model.GetEntityType(assembly.GetType("GenAttr.Thing", throwOnError: true)!);
        Assert.Equal("bases", thing.TableName);
        Assert.Equal("base_name", thing.FindProperty("Name")!.ColumnName);
        Assert.Equal(10, thing.FindProperty("Code")!.MaxLength);
        Assert.Equal("tag_field", thing.FindProperty("Tag")!.ColumnName);
        Assert.Equal("own_column", thing.FindProperty("Own")!.ColumnName);
        Assert.Equal("Plain", thing.FindProperty("Plain")!.ColumnName);

        var plain = db.Model.GetEntityType(assembly.GetType("GenAttr.Plain", throwOnError: true)!);
        Assert.Equal("Plains", plain.TableName);
        Assert.Equal(["Id"], plain.PrimaryKey!.Properties.Select(p => p.Name));

        // 'new' hides the attributed declaration: reflection does not read it, with or without generated code.
        var hiding = db.Model.GetEntityType(assembly.GetType("GenAttr.Hiding", throwOnError: true)!);
        Assert.Equal("Note", hiding.FindProperty("Note")!.ColumnName);
    }

    [Fact]
    public void Declarations_from_another_assembly_are_not_vouched_for()
    {
        var library = GeneratorHarness.CreateCompilation("""
            namespace GenAttrLib
            {
                public abstract class EntityBase
                {
                    public int Id { get; set; }

                    public string Label { get; set; } = "";
                }
            }
            """);
        using var image = new MemoryStream();
        Assert.True(library.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);

        var compilation = GeneratorHarness.CreateCompilation("""
            using Rarugitu.EfMicro;

            namespace GenAttrApp
            {
                public sealed class Order : GenAttrLib.EntityBase
                {
                    public string Number { get; set; } = "";
                }

                public sealed class OrderDb : MicroContext
                {
                    public MicroSet<Order> Orders { get; set; } = null!;
                }
            }
            """).AddReferences(MetadataReference.CreateFromImage(image.ToArray()));
        var (_, result) = GeneratorHarness.Run(compilation);

        var order = Registration(result, "GenAttrApp.Order");
        Assert.DoesNotContain("DeclaresNoAttributes", order.Flags, StringComparison.Ordinal); // its base type is declared elsewhere
        Assert.True(Vouched(order.Members["Number"]));
        Assert.False(Vouched(order.Members["Id"]));
        Assert.False(Vouched(order.Members["Label"]));
    }

    [Fact]
    public void Partial_declarations_another_generator_could_add_attributes_to_are_not_vouched_for()
    {
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation("""
            using Rarugitu.EfMicro;

            namespace GenAttrPartial
            {
                public partial class Widget
                {
                    public int Id { get; set; }

                    public partial string Name { get; set; }

                    public partial string Name { get => field ?? ""; set; }
                }

                public class Gadget : Widget;

                public class PartialDb : MicroContext
                {
                    public MicroSet<Widget> Widgets { get; set; } = null!;

                    public MicroSet<Gadget> Gadgets { get; set; } = null!;
                }
            }
            """));

        foreach (var name in new[] { "Widget", "Gadget" })
        {
            var type = Registration(result, "GenAttrPartial." + name);
            Assert.DoesNotContain("DeclaresNoAttributes", type.Flags, StringComparison.Ordinal);
            Assert.True(Vouched(type.Members["Id"]));
            Assert.False(Vouched(type.Members["Name"]));
        }
    }

    /// <summary>Whether a member's flags character says it declares no attributes (8, see <c>GeneratedCodeRegistry.RegisterEntity</c>).</summary>
    private static bool Vouched(char flags) => ((flags - 'A') & 8) != 0;

    /// <summary>The flags and the members (name to flags character) a type is registered with.</summary>
    private static (string Flags, Dictionary<string, char> Members) Registration(GeneratorDriverRunResult result, string type)
    {
        var source = GeneratorHarness.Generated(result).Single(s => s.HintName == "EfMicro.Entities.g.cs").SourceText.ToString();
        var line = source.Split('\n').Single(l => l.Contains($"typeof(global::{type}),", StringComparison.Ordinal));
        var match = RegistrationPattern().Match(line);
        Assert.True(match.Success, line);
        return (match.Groups["flags"].Value, match.Groups["members"].Value.Split("\\0").ToDictionary(m => m[1..], m => m[0]));
    }

    [GeneratedRegex("""typeof\([^)]*\), (?<flags>[^"]*), "(?<members>[^"]*)",""")]
    private static partial Regex RegistrationPattern();
}
