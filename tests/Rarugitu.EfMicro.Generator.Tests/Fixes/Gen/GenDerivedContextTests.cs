using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Rarugitu.EfMicro.Generator.Analyzers;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>A context derived in another assembly does not get the configuration classes applied to its base context; EFM1013 says which.</summary>
public sealed class GenDerivedContextTests
{
    private const string App = """
        using Rarugitu.EfMicro;

        namespace GenDerivedApp
        {
            public class Doc { public int Id { get; set; } public int TenantId { get; set; } }

            public class Note { public int Id { get; set; } }

            internal sealed class DocConfiguration : IEntityTypeConfiguration<Doc>
            {
                public void Configure(EntityTypeBuilder<Doc> builder) => builder.HasQueryFilter(d => d.TenantId == 7);
            }

            public sealed class NoteConfiguration : IEntityTypeConfiguration<Note>
            {
                public void Configure(EntityTypeBuilder<Note> builder) => builder.ToTable("notes");
            }

            public class AppDb : MicroContext
            {
                public MicroSet<Doc> Docs { get; set; } = null!;
            }

            public class ByHandDb : MicroContext
            {
                public MicroSet<Doc> Docs { get; set; } = null!;

                protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new DocConfiguration());
            }

            public class GenericDb<T> : MicroContext
            {
                public MicroSet<Doc> Docs { get; set; } = null!;

                public MicroSet<Note> Notes { get; set; } = null!;
            }

            public class SameProjectDb : AppDb;

            public static class Setup
            {
                public static void Configure(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new DocConfiguration());
            }
        }
        """;

    /// <summary>The ways a project refers to another one: its assembly, its reference assembly, or in an IDE its compilation.</summary>
    public enum ReferenceKind
    {
        Assembly,
        ReferenceAssembly,
        Compilation,
    }

    private static async Task<ImmutableArray<Diagnostic>> Analyze(string source, ReferenceKind kind = ReferenceKind.Assembly)
    {
        var (app, _) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(App).WithAssemblyName("GenDerived.App"));
        MetadataReference reference;
        if (kind == ReferenceKind.Compilation)
        {
            reference = app.ToMetadataReference();
        }
        else
        {
            using var image = new MemoryStream();
            var isReference = kind == ReferenceKind.ReferenceAssembly;
            var emitted = app.Emit(image, options: new EmitOptions(metadataOnly: isReference, includePrivateMembers: !isReference), cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            reference = MetadataReference.CreateFromImage(image.ToArray());
        }

        var (output, _) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation("using Rarugitu.EfMicro;\nusing GenDerivedApp;\n" + source).AddReferences(reference));
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        var diagnostics = await output.WithAnalyzers([new ContextCoverageAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(diagnostics, d => d.Id == "AD0001"); // the analyzer threw
        return [.. diagnostics.Where(d => d.Id == "EFM1013").OrderBy(d => d.Location.SourceSpan.Start)];
    }

    [Theory]
    [InlineData(ReferenceKind.Assembly)]
    [InlineData(ReferenceKind.ReferenceAssembly)]
    [InlineData(ReferenceKind.Compilation)]
    public async Task EFM1013_names_the_classes_a_derived_context_does_not_get(ReferenceKind kind)
    {
        var diagnostics = await Analyze(
            """
            public class TestDb : AppDb;

            public abstract class TestBase : GenericDb<int>;

            public class SecondDb : TestBase
            {
                protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new NoteConfiguration());
            }

            public class ThirdDb : TestBase;
            """,
            kind);

        Assert.Equal(3, diagnostics.Length);
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains("'TestDb' derives from 'GenDerivedApp.AppDb' in the assembly 'GenDerived.App'", diagnostics[0].GetMessage(), StringComparison.Ordinal);
        Assert.Contains("they set: GenDerivedApp.DocConfiguration. Apply", diagnostics[0].GetMessage(), StringComparison.Ordinal);
        Assert.Contains("they set: GenDerivedApp.DocConfiguration. Apply", diagnostics[1].GetMessage(), StringComparison.Ordinal);
        Assert.Contains("they set: GenDerivedApp.DocConfiguration, GenDerivedApp.NoteConfiguration. Apply", diagnostics[2].GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public class TestDb : ByHandDb;")] // the base context applies them where derived contexts inherit it
    [InlineData("public class TestDb : AppDb { protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new DocSetup()); } public class DocSetup : IEntityTypeConfiguration<Doc> { public void Configure(EntityTypeBuilder<Doc> b) { } }")]
    [InlineData("public class TestDb : AppDb { protected override void OnModelCreating(ModelBuilder modelBuilder) { base.OnModelCreating(modelBuilder); Setup.Configure(modelBuilder); } }")]
    [InlineData("public class OwnDb : MicroContext { public MicroSet<Doc> Docs { get; set; } = null!; }")]
    public async Task EFM1013_not_reported_when_nothing_is_lost_or_the_classes_may_be_applied_by_hand(string source)
        => Assert.Empty(await Analyze(source));

    [Fact]
    public async Task EFM1013_can_be_allowed_for_one_context()
    {
        var diagnostics = await Analyze(
            """
            #pragma warning disable EFM1013 // reads every tenant on purpose
            public class AdminDb : AppDb;
            #pragma warning restore EFM1013

            public class TestDb : AppDb;
            """);

        Assert.Contains("'TestDb'", Assert.Single(diagnostics, d => !d.IsSuppressed).GetMessage(), StringComparison.Ordinal);
    }
}
