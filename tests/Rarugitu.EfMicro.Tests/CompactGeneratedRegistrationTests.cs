using Rarugitu.EfMicro.Internal;

namespace Rarugitu.EfMicro.Tests;

/// <summary>
/// The compact registration the generator emits (one module initializer per assembly, one call per type; ARCHITECTURE.md §8):
/// the member list is one encoded string, parsed on first use, and the accessors and constructors are created on first use.
/// </summary>
public sealed class CompactGeneratedRegistrationTests
{
    private static int _accessorFactoryCalls;
    private static int _constructorFactoryCalls;

    static CompactGeneratedRegistrationTests()
    {
        // 'F' = NotNull, 'B' = NotNull without a setter, 'E' = Unknown with a setter, 'G' = Nullable with a setter.
        GeneratedCodeRegistry.RegisterEntity(
            typeof(CompactThing),
            "FId\0BName\0ENote\0GAlias",
            () =>
            {
                Interlocked.Increment(ref _accessorFactoryCalls);
                return
                [
                    new GeneratedPropertyAccessor<CompactThing, int>(nameof(CompactThing.Id), static e => e.Id, static (e, v) => e.Id = v, GeneratedNullability.NotNull),
                    new GeneratedPropertyAccessor<CompactThing, string>(nameof(CompactThing.Name), static e => e.Name, null, GeneratedNullability.NotNull),
                    new GeneratedPropertyAccessor<CompactThing, string?>(nameof(CompactThing.Note), static e => e.Note, static (e, v) => e.Note = v, GeneratedNullability.Unknown),
                    new GeneratedPropertyAccessor<CompactThing, string?>(nameof(CompactThing.Alias), static e => e.Alias, static (e, v) => e.Alias = v, GeneratedNullability.Nullable),
                ];
            },
            createInstance: null,
            () =>
            {
                Interlocked.Increment(ref _constructorFactoryCalls);
                return [new GeneratedConstructor(["name"], [typeof(string)], static args => new CompactThing((string)args[0]!))];
            },
            isComplete: true);

        GeneratedCodeRegistry.RegisterEntity(typeof(SimpleThing), "FId", static () => [], static _ => new SimpleThing(), null, isComplete: true);
        GeneratedCodeRegistry.RegisterEntity(typeof(BareThing), "", static () => [], null, null, isComplete: false);
    }

    [Fact]
    public void Members_are_decoded_from_the_compact_list()
    {
        Assert.True(GeneratedCodeRegistry.TryGetEntity<CompactThing>(out var info));

        Assert.Equal(["Id", "Name", "Note", "Alias"], info.Members.Select(m => m.Name));
        Assert.Equal(
            [GeneratedNullability.NotNull, GeneratedNullability.NotNull, GeneratedNullability.Unknown, GeneratedNullability.Nullable],
            info.Members.Select(m => m.Nullability));
        Assert.Equal([true, false, true, true], info.Members.Select(m => m.CanSet));
        Assert.Same(info.Members, info.Members);
        Assert.True(info.IsComplete);
    }

    [Fact]
    public void A_model_is_built_without_creating_the_accessors_and_binds_the_generated_constructor()
    {
        using var db = new CompactContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);
        var entity = db.Entity<CompactThing>();

        Assert.Equal(0, Volatile.Read(ref _accessorFactoryCalls));
        Assert.Equal(["name"], entity.ConstructorBinding.Parameters.Select(p => p.ParameterName));
        Assert.Equal(1, Volatile.Read(ref _constructorFactoryCalls));
        Assert.True(entity.FindProperty(nameof(CompactThing.Alias))!.IsNullable);
        Assert.False(entity.FindProperty(nameof(CompactThing.Name))!.IsNullable);

        var thing = (CompactThing)entity.ConstructorBinding.CreateInstance(["a"]);
        entity.FindProperty(nameof(CompactThing.Id))!.Accessor.SetValue(thing, 7);
        Assert.Equal((7, "a"), (thing.Id, thing.Name));
        Assert.Equal(1, Volatile.Read(ref _accessorFactoryCalls));
    }

    [Fact]
    public void A_public_parameterless_factory_describes_the_only_constructor()
    {
        Assert.True(GeneratedCodeRegistry.TryGetEntity<SimpleThing>(out var info));

        var constructor = Assert.Single(info.Constructors!);
        Assert.Empty(constructor.ParameterNames);
        Assert.Empty(constructor.ParameterTypes);
        Assert.True(constructor.IsPublic);
        Assert.False(constructor.IsImplicitStructDefault);
        Assert.IsType<SimpleThing>(constructor.Factory([]));
        Assert.Same(info.Constructors, info.Constructors);
    }

    [Fact]
    public void Without_constructor_factories_constructors_are_inspected_by_reflection()
    {
        Assert.True(GeneratedCodeRegistry.TryGetEntity<BareThing>(out var info));

        Assert.Null(info.Constructors);
        Assert.Empty(info.Members);
        Assert.False(info.IsComplete);
    }

    [Fact]
    public void Complete_information_wins_over_incomplete_information_in_either_order()
    {
        GeneratedCodeRegistry.RegisterEntity(typeof(RacedThing), "FId", static () => [], null, null, isComplete: true);
        GeneratedCodeRegistry.RegisterEntity(typeof(RacedThing), "", static () => [], null, null, isComplete: false);
        Assert.True(GeneratedCodeRegistry.TryGetEntity<RacedThing>(out var info));
        Assert.True(info.IsComplete);

        GeneratedCodeRegistry.RegisterEntity(typeof(OtherRacedThing), "", static () => [], null, null, isComplete: false);
        GeneratedCodeRegistry.RegisterEntity(typeof(OtherRacedThing), "FId", static () => [], null, null, isComplete: true);
        Assert.True(GeneratedCodeRegistry.TryGetEntity<OtherRacedThing>(out info));
        Assert.True(info.IsComplete);
    }

    [Theory]
    [InlineData("Id")] // no flags character before the name
    [InlineData("F")] // a flags character without a name
    [InlineData("FId\0")] // an empty entry
    [InlineData("ZId")] // flags out of range
    public void A_malformed_member_list_fails_with_a_clear_message(string members)
    {
        GeneratedCodeRegistry.RegisterEntity(typeof(BrokenThing), members, static () => [], null, null, isComplete: true);
        Assert.True(GeneratedCodeRegistry.TryGetEntity<BrokenThing>(out var info));

        var error = Assert.Throws<InvalidOperationException>(() => info.Members);
        Assert.Contains("BrokenThing", error.Message, StringComparison.Ordinal);
        Assert.Contains("source generator", error.Message, StringComparison.Ordinal);
    }

    public sealed class CompactThing(string name)
    {
        public int Id { get; set; }

        public string Name { get; } = name;

        public string? Note { get; set; }

        public string? Alias { get; set; }
    }

    public sealed class CompactContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<CompactThing> Things { get; set; } = null!;
    }

    public sealed class SimpleThing
    {
        public int Id { get; set; }
    }

    public sealed class BareThing
    {
        public int Id { get; set; }
    }

    public sealed class RacedThing
    {
        public int Id { get; set; }
    }

    public sealed class OtherRacedThing
    {
        public int Id { get; set; }
    }

    public sealed class BrokenThing
    {
        public int Id { get; set; }
    }
}
