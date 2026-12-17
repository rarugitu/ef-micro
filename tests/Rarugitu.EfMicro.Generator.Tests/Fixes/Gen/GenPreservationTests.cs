using Microsoft.CodeAnalysis;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>
/// G-3: the <c>[DynamicDependency]</c> stub of a type generated code cannot name uses the name ILC resolves: nested types
/// separated by '.', not '+' (which gives IL2036 and preserves nothing). Verified with a NativeAOT publish; see the gen fix notes.
/// </summary>
public sealed class GenPreservationTests
{
    [Fact]
    public void Private_nested_entities_are_preserved_by_a_name_ILC_resolves()
    {
        var compilation = GeneratorHarness.CreateCompilation("""
            using Rarugitu.EfMicro;

            namespace GenG3
            {
                public sealed class NestedDb : MicroContext
                {
                    private MicroSet<Secret> Secrets { get; set; } = null!;

                    private sealed class Secret
                    {
                        public int Id { get; set; }
                    }
                }
            }
            """);
        var (_, result) = GeneratorHarness.Run(compilation);
        var sources = string.Join("\n", GeneratorHarness.Generated(result).Select(s => s.SourceText.ToString()));
        var assemblyName = compilation.AssemblyName!;

        Assert.Contains($"\"GenG3.NestedDb.Secret\", \"{assemblyName}\")]", sources, StringComparison.Ordinal);
        Assert.DoesNotContain("NestedDb+Secret\"", sources, StringComparison.Ordinal);
    }

    [Fact]
    public void File_local_entities_are_preserved_by_their_metadata_name()
    {
        var compilation = GeneratorHarness.CreateCompilation("""
            using Rarugitu.EfMicro;

            namespace GenG3
            {
                file sealed class Memo
                {
                    public int Id { get; set; }
                }

                public sealed class MemoDb : MicroContext
                {
                    private MicroSet<Memo> Memos { get; set; } = null!;
                }
            }
            """);
        var memo = compilation.GetSymbolsWithName("Memo", SymbolFilter.Type, TestContext.Current.CancellationToken).OfType<INamedTypeSymbol>().Single();
        var (_, result) = GeneratorHarness.Run(compilation);
        var sources = string.Join("\n", GeneratorHarness.Generated(result).Select(s => s.SourceText.ToString()));

        Assert.StartsWith("<Source0>F", memo.MetadataName, StringComparison.Ordinal);
        Assert.Contains($"\"GenG3.{memo.MetadataName}\", \"{compilation.AssemblyName}\")]", sources, StringComparison.Ordinal);
    }
}
