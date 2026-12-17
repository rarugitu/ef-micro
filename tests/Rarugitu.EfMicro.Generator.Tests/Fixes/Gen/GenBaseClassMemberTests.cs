using Microsoft.CodeAnalysis;
using Rarugitu.EfMicro.Internal;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>
/// M-4 (generator side): private setters and get-only auto-properties declared on a generic base class get working
/// generated accessors; on a base class from another assembly the generator leaves them to the reflection fallback
/// instead of describing them as not settable.
/// </summary>
public sealed class GenBaseClassMemberTests
{
    [Fact]
    public void Generic_base_class_private_setters_and_get_only_properties_get_generated_accessors()
    {
        var assembly = GeneratorHarness.CompileAndLoad("""
            using System;
            using Rarugitu.EfMicro;

            namespace GenM4
            {
                public abstract class EntityBase<TKey>
                    where TKey : struct, IEquatable<TKey>
                {
                    public TKey Id { get; private set; }

                    public DateTime CreatedAt { get; }

                    public string? Tag { get; protected init; }
                }

                public abstract class Named<TName, TKey> : EntityBase<TKey>
                    where TName : class
                    where TKey : struct, IEquatable<TKey>
                {
                    public TName Name { get; private set; } = null!;
                }

                public sealed class Invoice : Named<string, int>
                {
                    public decimal Total { get; set; }
                }

                public sealed class InvoiceDb : MicroContext
                {
                    public MicroSet<Invoice> Invoices { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
                }
            }
            """);

        using var db = (MicroContext)Activator.CreateInstance(assembly.GetType("GenM4.InvoiceDb", throwOnError: true)!)!;
        var invoice = db.Model.GetEntityType(assembly.GetType("GenM4.Invoice", throwOnError: true)!);
        var instance = invoice.ConstructorBinding.CreateInstance([]);
        Assert.Empty(invoice.ConstructorBinding.Parameters);

        var values = new Dictionary<string, object?>
        {
            ["Id"] = 42,
            ["CreatedAt"] = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            ["Tag"] = "t",
            ["Name"] = "INV-1",
            ["Total"] = 9.5m,
        };
        foreach (var (name, value) in values)
        {
            var accessor = invoice.FindProperty(name)!.Accessor;
            Assert.IsAssignableFrom<GeneratedPropertyAccessor>(accessor);
            Assert.True(accessor.CanSet, name);
            accessor.SetValue(instance, value);
            Assert.Equal(value, accessor.GetValue(instance));
        }
    }

    [Fact]
    public void Base_class_members_from_another_assembly_without_a_visible_setter_are_left_to_reflection()
    {
        var library = GeneratorHarness.CreateCompilation("""
            namespace GenM4Lib
            {
                public abstract class EntityBase
                {
                    public int Id { get; private set; }

                    public System.DateTime CreatedAt { get; }

                    public string? Label { get; protected set; }

                    public string Computed => "x";

                    protected string _code = "";

                    public string Code => _code;
                }
            }
            """);
        using var image = new MemoryStream();
        Assert.True(library.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);

        var compilation = GeneratorHarness.CreateCompilation("""
            using Rarugitu.EfMicro;

            namespace GenM4
            {
                public sealed class Order : GenM4Lib.EntityBase
                {
                    public string Number { get; set; } = "";
                }

                public sealed class OrderDb : MicroContext
                {
                    public MicroSet<Order> Orders { get; set; } = null!;
                }
            }
            """).AddReferences(MetadataReference.CreateFromImage(image.ToArray()));
        var (output, result) = GeneratorHarness.Run(compilation);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning));

        // Each member the generator can access has an accessor (GeneratedPropertyAccessor<GenM4.Order, T>("Name", ...)).
        var order = GeneratorHarness.Generated(result).Single(s => s.HintName.StartsWith("EfMicro.Entity.GenM4_Order_", StringComparison.Ordinal)).SourceText.ToString();
        Assert.Contains(">(\"Number\"", order, StringComparison.Ordinal);
        Assert.Contains(">(\"Label\"", order, StringComparison.Ordinal); // protected setter: visible, [UnsafeAccessor]
        Assert.DoesNotContain(">(\"Id\"", order, StringComparison.Ordinal); // private setter: invisible here
        Assert.DoesNotContain(">(\"CreatedAt\"", order, StringComparison.Ordinal); // backing field: invisible here
        Assert.DoesNotContain(">(\"Computed\"", order, StringComparison.Ordinal);
        Assert.Contains(">(\"Code\"", order, StringComparison.Ordinal); // protected field: visible, [UnsafeAccessor]
    }
}
