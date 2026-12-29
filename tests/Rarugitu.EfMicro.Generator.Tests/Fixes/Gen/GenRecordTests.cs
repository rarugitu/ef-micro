using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>
/// F49: queries read the constructor arguments of positional records as their members. The generator keeps what identifies
/// those records in trimmed apps, and reports the members that a record declares or changes itself.
/// </summary>
public sealed class GenRecordTests
{
    private const string Model = """
        using System.Collections.Generic;
        using System.Linq;
        using Rarugitu.EfMicro;

        namespace GenF49
        {
            public sealed class Item { public int Id { get; set; } public string Name { get; set; } = ""; }

            public sealed class ShopDb(MicroContextOptions options) : MicroContext(options)
            {
                public MicroSet<Item> Items { get; set; } = null!;

                public static string Sql<T>(System.Func<ShopDb, IQueryable<T>> query)
                {
                    using var db = new ShopDb(new MicroContextOptionsBuilder().UseNpgsql("Host=none").Options);
                    return query(db).ToQueryString();
                }
            }
        }
        """;

    private const string Records = """
        using System.Linq;

        namespace GenF49
        {
            public record Row(int Id, string Name);
            public sealed record Derived(int Id, string Name, int More) : Row(Id, Name!);
            public sealed record Trimming(int Id, string Name) : Row(Id, Name.Trim());
            public sealed record Swapped(string Name, int Id) : Row(Name: Name, Id: Id + 1);
            public sealed record Declared(int Id, string Name) { public string Name { get; init; } = Name.Trim(); }
            public partial record struct Parts(int Id, string Name);
            public partial record struct Parts { public string Name { get; set; } = Name.Trim(); }
            public sealed record Generic<T>(T Id, string Name) { public string Name { get; init; } = Name.Trim(); }
            public abstract record Named { public abstract string Name { get; init; } }
            public sealed record Overriding(int Id, string Name) : Named;
            public sealed class Plain(int id, string name) { public int Id { get; } = id; public string Name { get; } = name; }

            public static class Queries
            {
                private sealed record Nested<T>(T Id, string @event);

                private sealed record Outside(int Id);

                private static Outside NotAQuery() => new(1);

                public static string KeptRow() => ShopDb.Sql(db => db.Items.Select(i => new Row(i.Id, i.Name)).Where(r => r.Name == "a").Select(r => r.Id));
                public static string KeptDerived() => ShopDb.Sql(db => db.Items.Select(i => new Derived(i.Id, i.Name, 1)).Where(r => r.Name == "a").Select(r => r.Id));
                public static string KeptOverriding() => ShopDb.Sql(db => from r in (from i in db.Items select new Overriding(i.Id, i.Name)) where r.Name == "a" select r.Id);
                public static string KeptNested() => ShopDb.Sql(db => db.Items.Select(i => new Nested<int>(i.Id, i.Name)).Where(r => r.@event == "a").Select(r => r.Id));

                public static string ChangedTrimming() => ShopDb.Sql(db => db.Items.Select(i => new Trimming(i.Id, i.Name)).Where(r => r.Name == "a"));
                public static string ChangedSwapped() => ShopDb.Sql(db => db.Items.Select(i => new Swapped(i.Name, i.Id)).Where(r => r.Id == 1));
                public static string ChangedDeclared() => ShopDb.Sql(db => db.Items.Select(i => new Declared(i.Id, i.Name)).Where(r => r.Name == "a"));
                public static string ChangedParts() => ShopDb.Sql(db => db.Items.Select(i => new Parts(i.Id, i.Name)).Where(r => r.Name == "a"));
                public static string ChangedGeneric() => ShopDb.Sql(db => db.Items.Select(i => new Generic<int>(i.Id, i.Name)).Where(r => r.Name == "a"));
                public static string ChangedKey() => ShopDb.Sql(db => db.Items.GroupBy(i => new Declared(i.Id, i.Name)).Select(g => g.Count()));
                public static string ChangedPlain() => ShopDb.Sql(db => db.Items.Select(i => new Plain(i.Id, i.Name)).Where(r => r.Name == "a"));

                public static string OtherMembers() => ShopDb.Sql(db => db.Items.Select(i => new Trimming(i.Id, i.Name)).Where(r => r.Id == 1).Select(r => r.Id))
                    + ShopDb.Sql(db => db.Items.Select(i => new Generic<int>(i.Id, i.Name)).Where(r => r.Id == 1).Select(r => r.Id));
            }
        }
        """;

    [Fact]
    public void Records_in_queries_are_kept_and_changed_members_are_reported()
    {
        var (output, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(Model, Records));
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning));

        string[] Lines(string file, string start) =>
        [
            .. GeneratorHarness.Generated(result).Single(s => s.HintName == file).SourceText.ToString().Split('\n')
                .Where(l => l.Contains(start, StringComparison.Ordinal))
                .Select(l => l[(l.IndexOf(start, StringComparison.Ordinal) + start.Length)..].Replace(", \"" + output.AssemblyName + "\"", "", StringComparison.Ordinal)),
        ];

        Assert.Equal(
            [
                "\"Deconstruct\", \"GenF49.Declared\")]",
                "\"Deconstruct\", \"GenF49.Derived\")]",
                "\"Deconstruct\", \"GenF49.Generic`1\")]",
                "\"Deconstruct\", \"GenF49.Overriding\")]",
                "\"Name\", \"GenF49.Overriding\")]",
                "\"Deconstruct\", \"GenF49.Parts\")]",
                "\"Deconstruct\", \"GenF49.Queries.Nested`1\")]",
                "\"Deconstruct\", \"GenF49.Row\")]",
                "\"Deconstruct\", \"GenF49.Swapped\")]",
                "\"Deconstruct\", \"GenF49.Trimming\")]",
            ],
            Lines("EfMicro.ConstructedRecords.g.cs", "DynamicDependency("));
        Assert.Equal(
            [
                "\"GenF49.Declared\", \"Name\")]",
                "\"GenF49.Generic`1\", \"Name\")]",
                "\"GenF49.Parts\", \"Name\")]",
                "\"GenF49.Swapped\", \"Id\")]",
                "\"GenF49.Trimming\", \"Name\")]",
            ],
            Lines("EfMicro.RecordMembers.g.cs", "GeneratedRecordMember("));
    }

    [Fact]
    public void The_run_time_rejects_the_reported_members()
    {
        var assembly = GeneratorHarness.CompileAndLoad(Model, Records);
        foreach (var query in assembly.GetType("GenF49.Queries", throwOnError: true)!.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            if (query.Name.StartsWith("Changed", StringComparison.Ordinal))
            {
                var error = Assert.Throws<InvalidOperationException>(() => (string)query.Invoke(null, BindingFlags.DoNotWrapExceptions, null, null, null)!);
                Assert.Contains("is not known, because", error.Message, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains("WHERE", (string)query.Invoke(null, BindingFlags.DoNotWrapExceptions, null, null, null)!, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void A_record_of_another_assembly_is_reported_before_its_code_has_run()
    {
        const string Library = """
            namespace GenF49Library
            {
                public record Row(int Id, string Name);
                public sealed record Declared(int Id, string Name) { public string Name { get; init; } = Name.Trim(); }
            }
            """;
        const string App = """
            using System.Linq;
            using GenF49Library;

            namespace GenF49
            {
                public static class Queries
                {
                    public static string Kept() => ShopDb.Sql(db => db.Items.Select(i => new Row(i.Id, i.Name)).Where(r => r.Name == "a"));
                    public static string Changed() => ShopDb.Sql(db => db.Items.Select(i => new Declared(i.Id, i.Name)).Where(r => r.Name == "a"));
                }
            }
            """;
        var (library, _) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(Library));
        using var libraryImage = Emit(library);
        var (app, result) = GeneratorHarness.Run(GeneratorHarness.CreateCompilation(Model, App).AddReferences(MetadataReference.CreateFromImage(libraryImage.ToArray())));
        using var appImage = Emit(app);
        Assert.Contains(
            $"DynamicDependency(\"Deconstruct\", \"GenF49Library.Row\", \"{library.AssemblyName}\")",
            GeneratorHarness.Generated(result).Single(s => s.HintName == "EfMicro.ConstructedRecords.g.cs").SourceText.ToString(),
            StringComparison.Ordinal);

        var context = new AssemblyLoadContext("generator-test-" + Guid.NewGuid().ToString("N"));
        context.LoadFromStream(libraryImage);
        var queries = context.LoadFromStream(appImage).GetType("GenF49.Queries", throwOnError: true)!;

        Assert.Contains("WHERE", (string)queries.GetMethod("Kept")!.Invoke(null, null)!, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => queries.GetMethod("Changed")!.Invoke(null, BindingFlags.DoNotWrapExceptions, null, null, null));
    }

    private static MemoryStream Emit(Compilation compilation)
    {
        var stream = new MemoryStream();
        var emit = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        stream.Position = 0;
        return stream;
    }
}
