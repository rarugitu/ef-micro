using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Rarugitu.EfMicro.Generator.Analyzers;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>G-7: entity types from another assembly without generated code of their own are reported (Info, EFM1010).</summary>
public sealed class GenForeignEntityTests
{
    private const string Domain = """
        namespace GenG7Domain
        {
            public class Customer
            {
                private Customer() { }

                public Customer(string name) => Name = name;

                public int Id { get; private set; }

                public string Name { get; private set; } = "";
            }
        }
        """;

    private const string Consumer = """
        using Rarugitu.EfMicro;

        namespace GenG7App
        {
            public sealed class ShopDb : MicroContext
            {
                public MicroSet<GenG7Domain.Customer> Customers { get; set; } = null!;

                public MicroSet<Local> Locals { get; set; } = null!;
            }

            public class Local
            {
                public int Id { get; set; }
            }
        }
        """;

    private static MetadataReference Emit(Compilation compilation)
    {
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private static async Task<ImmutableArray<Diagnostic>> Analyze(MetadataReference domain)
    {
        var (consumer, _) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(Consumer).AddReferences(domain));
        var diagnostics = await consumer.WithAnalyzers([new ContextCoverageAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return [.. diagnostics.Where(d => d.Id.StartsWith("EFM", StringComparison.Ordinal))];
    }

    [Fact]
    public async Task EFM1010_names_an_entity_type_from_an_assembly_without_generated_code()
    {
        var domain = GeneratorHarness.CreateCompilation(Domain).WithAssemblyName("GenG7.Domain");
        var diagnostic = Assert.Single(await Analyze(Emit(domain)));
        Assert.Equal("EFM1010", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
        Assert.Contains("'GenG7Domain.Customer'", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("reference Rarugitu.EfMicro in 'GenG7.Domain'", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Equal("ShopDb", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).GetSubText(diagnostic.Location.SourceSpan).ToString());
    }

    [Fact]
    public async Task EFM1010_not_reported_when_the_domain_assembly_generates_code_for_the_type()
    {
        // The domain project references EF Micro and declares a context that reaches the type: its generator describes the
        // type completely, and that registration replaces the partial one at run time.
        var domain = GeneratorHarness.CreateCompilation(Domain, """
            namespace GenG7Domain
            {
                public sealed class DomainDb : Rarugitu.EfMicro.MicroContext
                {
                    public Rarugitu.EfMicro.MicroSet<Customer> Customers { get; set; } = null!;
                }
            }
            """).WithAssemblyName("GenG7.Domain");
        var (generated, _) = GeneratorHarness.Run(domain);
        Assert.Empty(await Analyze(Emit(generated)));
    }
}
