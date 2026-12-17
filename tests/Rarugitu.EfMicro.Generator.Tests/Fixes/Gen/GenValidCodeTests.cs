using System.Reflection;
using Rarugitu.EfMicro.Internal;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>G-1: valid code the generator used to break (file-local types, obsolete-as-error and experimental members, long names).</summary>
public sealed class GenValidCodeTests
{
    private static MicroContext Create(Assembly assembly, string name)
    {
        var type = assembly.GetType(name) ?? assembly.GetTypes().Single(t => t.Name.EndsWith("__" + name, StringComparison.Ordinal));
        return (MicroContext)Activator.CreateInstance(type, nonPublic: true)!;
    }

    private static IEntityType Entity(MicroContext context, string name)
        => context.Model.EntityTypes.Single(e => e.ClrType.Name == name || e.ClrType.Name.EndsWith("__" + name, StringComparison.Ordinal));

    [Fact]
    public void File_local_context_entity_and_configuration_compile_and_fall_back_to_reflection()
    {
        var assembly = GeneratorHarness.CompileAndLoad("""
            using Rarugitu.EfMicro;

            namespace GenG1
            {
                file class Note
                {
                    public int Id { get; set; }

                    public string Text { get; private set; } = "";
                }

                file sealed class NoteConfiguration : IEntityTypeConfiguration<Note>
                {
                    public void Configure(EntityTypeBuilder<Note> builder) => builder.ToTable("file_notes");
                }

                file sealed class NotesDb : MicroContext
                {
                    public MicroSet<Note> Notes { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");

                    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new NoteConfiguration());
                }
            }
            """);

        using var db = Create(assembly, "NotesDb");
        var note = Entity(db, "Note");
        Assert.Equal("file_notes", note.TableName);
        Assert.IsNotAssignableFrom<GeneratedPropertyAccessor>(note.FindProperty("Text")!.Accessor);
        Assert.NotNull(db.GetType().GetProperty("Notes")!.GetValue(db)); // sets initialized by reflection
    }

    [Fact]
    public void Entity_reached_from_a_file_local_context_still_gets_generated_code()
    {
        var assembly = GeneratorHarness.CompileAndLoad("""
            using Rarugitu.EfMicro;

            namespace GenG1
            {
                public class Item
                {
                    public int Id { get; private set; }
                }

                file sealed class ItemsDb : MicroContext
                {
                    public MicroSet<Item> Items { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
                }
            }
            """);

        using var db = Create(assembly, "ItemsDb");
        Assert.IsAssignableFrom<GeneratedPropertyAccessor>(Entity(db, "Item").FindProperty("Id")!.Accessor);
    }

    [Fact]
    public void Obsolete_as_error_and_experimental_members_compile()
    {
        var assembly = GeneratorHarness.CompileAndLoad("""
            #pragma warning disable APP003 // the user's own use of the experimental type
            using System;
            using System.ComponentModel.DataAnnotations.Schema;
            using System.Diagnostics.CodeAnalysis;
            using Rarugitu.EfMicro;

            namespace GenG1
            {
                public class Product
                {
                    public int Id { get; set; }

                    public string Name { get; set; } = "";

                    [NotMapped, Obsolete("Use Name", error: true)]
                    public string Title { get => Name; set => Name = value; }

                    [Obsolete("Still stored", error: true)]
                    public string Legacy { get; set; } = "";

                    [Obsolete("Soon gone", DiagnosticId = "APP002")]
                    public string? Old { get; set; }

                    [Experimental("APP001")]
                    public string? Beta { get; set; }

                    public int? GadgetId { get; set; }

                    public Gadget? Gadget { get; set; }
                }

                [Experimental("APP003")]
                public class Gadget
                {
                    public int Id { get; set; }
                }

                public sealed class ProductDb : MicroContext
                {
                    public MicroSet<Product> Products { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
                }
            }
            """);

        using var db = Create(assembly, "GenG1.ProductDb");
        var product = Entity(db, "Product");
        Assert.Null(product.FindProperty("Title"));
        var instance = product.ConstructorBinding.CreateInstance([]);
        foreach (var name in new[] { "Legacy", "Old", "Beta" })
        {
            var accessor = product.FindProperty(name)!.Accessor;
            Assert.IsAssignableFrom<GeneratedPropertyAccessor>(accessor);
            accessor.SetValue(instance, name + "!");
            Assert.Equal(name + "!", accessor.GetValue(instance));
        }

    }

    [Fact]
    public void Long_type_names_get_short_hint_names()
    {
        var ns = string.Join(".", Enumerable.Range(0, 30).Select(i => "Namespace" + i));
        var source = $$"""
            using Rarugitu.EfMicro;

            namespace {{ns}}
            {
                public class {{new string('E', 200)}}
                {
                    public int Id { get; set; }
                }

                public sealed class {{new string('D', 200)}} : MicroContext
                {
                    public MicroSet<{{new string('E', 200)}}> Items { get; set; } = null!;
                }
            }
            """;
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(source));
        var hints = GeneratorHarness.Generated(result).Select(s => s.HintName).ToList();
        Assert.Equal(3, hints.Count); // the entity, the context and the registrations of the assembly
        Assert.All(hints, h => Assert.True(h.Length <= 120, h));
        GeneratorHarness.CompileAndLoad(source);
    }
}
