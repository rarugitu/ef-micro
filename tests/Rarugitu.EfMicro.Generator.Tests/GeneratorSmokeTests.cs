using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Rarugitu.EfMicro.Generator.Tests;

public class GeneratorSmokeTests
{
    [Fact]
    public void Generator_runs_without_diagnostics()
    {
        var compilation = CSharpCompilation.Create(
            "Smoke",
            [CSharpSyntaxTree.ParseText("public class Customer { public int Id { get; set; } }", cancellationToken: TestContext.Current.CancellationToken)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new MicroSourceGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics, TestContext.Current.CancellationToken);

        Assert.Empty(diagnostics);
        Assert.Empty(driver.GetRunResult().Diagnostics);
    }
}
