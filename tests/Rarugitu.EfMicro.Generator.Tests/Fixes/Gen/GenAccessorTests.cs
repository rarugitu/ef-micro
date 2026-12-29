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
}
