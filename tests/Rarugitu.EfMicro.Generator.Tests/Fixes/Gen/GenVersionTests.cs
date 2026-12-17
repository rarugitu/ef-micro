using System.Reflection;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>G-8: the generator is versioned as the Rarugitu.EfMicro package it ships in, and stamps generated code with it.</summary>
public sealed class GenVersionTests
{
    [Fact]
    public void Generator_assembly_has_the_core_package_version()
    {
        var generator = typeof(MicroSourceGenerator).Assembly;
        var core = typeof(MicroContext).Assembly;
        Assert.Equal(core.GetName().Version, generator.GetName().Version);
        Assert.Equal(
            Informational(core),
            Informational(generator));
        Assert.NotEqual(new Version(0, 0, 0, 0), generator.GetName().Version);
    }

    [Fact]
    public void Generated_code_is_stamped_with_the_package_version()
    {
        var (_, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation("""
            using Rarugitu.EfMicro;

            namespace GenG8
            {
                public sealed class Db : MicroContext { public MicroSet<Item> Items { get; set; } = null!; }

                public class Item { public int Id { get; set; } }
            }
            """));

        var version = Informational(typeof(MicroContext).Assembly);
        Assert.Equal(version, SourceEmitter.GeneratorVersion);
        Assert.All(
            GeneratorHarness.Generated(result),
            source => Assert.Contains($"GeneratedCode(\"Rarugitu.EfMicro.Generator\", \"{version}\")", source.SourceText.ToString(), StringComparison.Ordinal));
    }

    private static string Informational(Assembly assembly)
    {
        var value = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var metadata = value.IndexOf('+', StringComparison.Ordinal);
        return metadata >= 0 ? value[..metadata] : value;
    }
}
