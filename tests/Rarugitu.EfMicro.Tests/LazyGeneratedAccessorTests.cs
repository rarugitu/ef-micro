using Rarugitu.EfMicro.Internal;

namespace Rarugitu.EfMicro.Tests;

/// <summary>
/// Generated accessors are created on first use (ARCHITECTURE.md §8): building a model reads only the members' metadata,
/// so start-up does not instantiate typed accessors for every type.
/// </summary>
public sealed class LazyGeneratedAccessorTests
{
    private static int _accessorFactoryCalls;

    static LazyGeneratedAccessorTests()
        => GeneratedCodeRegistry.RegisterEntity(new GeneratedEntityInfo<LazyThing>(
            [
                new GeneratedMember(nameof(LazyThing.Id), GeneratedNullability.NotNull, canSet: true),
                new GeneratedMember(nameof(LazyThing.Name), GeneratedNullability.NotNull, canSet: false),

                // Declared string? but generated as not nullable: shows the model reads the generated metadata.
                new GeneratedMember(nameof(LazyThing.Note), GeneratedNullability.NotNull, canSet: true),
            ],
            () =>
            {
                Interlocked.Increment(ref _accessorFactoryCalls);
                return
                [
                    new GeneratedPropertyAccessor<LazyThing, int>(nameof(LazyThing.Id), static e => e.Id, static (e, v) => e.Id = v, GeneratedNullability.NotNull),
                    new GeneratedPropertyAccessor<LazyThing, string>(nameof(LazyThing.Name), static e => e.Name, null, GeneratedNullability.NotNull),
                    new GeneratedPropertyAccessor<LazyThing, string?>(nameof(LazyThing.Note), static e => e.Note, static (e, v) => e.Note = v, GeneratedNullability.NotNull),
                ];
            },
            [
                new GeneratedConstructor([], Type.EmptyTypes, static _ => new LazyThing(), isPublic: false),
                new GeneratedConstructor(["name"], [typeof(string)], static args => new LazyThing((string)args[0]!)),
            ]));

    [Fact]
    public void Accessors_are_created_once_on_first_use()
    {
        using var db = new LazyContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);
        var entity = db.Entity<LazyThing>();

        // The model is built from the member metadata: CanSet (Name must be bound by a constructor) and nullability.
        Assert.Equal(0, Volatile.Read(ref _accessorFactoryCalls));
        Assert.Equal(["name"], entity.ConstructorBinding.Parameters.Select(p => p.ParameterName));
        Assert.False(entity.FindProperty(nameof(LazyThing.Note))!.IsNullable);

        var thing = new LazyThing("a");
        entity.FindProperty(nameof(LazyThing.Id))!.Accessor.SetValue(thing, 7);
        Assert.IsType<GeneratedPropertyAccessor<LazyThing, int>>(entity.FindProperty(nameof(LazyThing.Id))!.Accessor);
        Assert.Equal("a", entity.FindProperty(nameof(LazyThing.Name))!.Accessor.GetValue(thing));
        Assert.False(entity.FindProperty(nameof(LazyThing.Name))!.Accessor.CanSet);
        Assert.Equal(7, thing.Id);
        Assert.Equal(1, Volatile.Read(ref _accessorFactoryCalls));
    }

    [Fact]
    public void Members_of_eagerly_registered_information_come_from_its_accessors()
    {
        var info = new GeneratedEntityInfo<LazyThing>(
            [
                new GeneratedPropertyAccessor<LazyThing, int>(nameof(LazyThing.Id), static e => e.Id, static (e, v) => e.Id = v, GeneratedNullability.NotNull),
                new GeneratedPropertyAccessor<LazyThing, string?>(nameof(LazyThing.Note), static e => e.Note, null, GeneratedNullability.Nullable),
            ]);

        Assert.Equal([nameof(LazyThing.Id), nameof(LazyThing.Note)], info.Members.Select(m => m.Name));
        Assert.Equal([true, false], info.Members.Select(m => m.CanSet));
        Assert.Equal([GeneratedNullability.NotNull, GeneratedNullability.Nullable], info.Members.Select(m => m.Nullability));
    }

    public sealed class LazyThing
    {
        internal LazyThing()
        {
        }

        public LazyThing(string name) => Name = name;

        public int Id { get; set; }

        public string Name { get; private set; } = "";

        public string? Note { get; set; }
    }

    public sealed class LazyContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<LazyThing> Things { get; set; } = null!;
    }
}
