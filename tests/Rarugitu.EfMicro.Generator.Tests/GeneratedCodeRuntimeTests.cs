using System.Reflection;
using Rarugitu.EfMicro.Internal;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Generator.Tests;

/// <summary>Compiles a model with the generator, loads it and checks the runtime uses the generated code (ARCHITECTURE.md §8).</summary>
public sealed class GeneratedCodeRuntimeTests
{
    private static readonly Lazy<Assembly> Assembly = new(() => GeneratorHarness.CompileAndLoad(TestSources.Domain, TestSources.Contexts));

    private static Type TypeOf(string name) => Assembly.Value.GetType(name, throwOnError: true)!;

    private static MicroContext Create(string contextName) => (MicroContext)Activator.CreateInstance(TypeOf(contextName))!;

    private static IEntityType Entity(MicroContext context, string name) => context.Model.GetEntityType(TypeOf(name));

    [Fact]
    public void Contexts_and_reachable_types_are_registered()
    {
        foreach (var name in new[] { "Shop.Domain.Customer", "Shop.Domain.Address", "Shop.Domain.Order", "Shop.Domain.OrderLine", "Shop.Domain.Dimensions", "Shop.Domain.Tag", "Shop.Domain.Note", "Shop.Domain.Catalog+Product" })
        {
            var info = FindRegistered(nameof(GeneratedCodeRegistry.TryGetEntity), TypeOf(name)) as GeneratedEntityInfo;
            Assert.True(info is { IsComplete: true }, name);
        }

        Assert.NotNull(FindRegistered(nameof(GeneratedCodeRegistry.TryGetContext), TypeOf("Shop.Data.ShopDb")));
        Assert.NotNull(FindRegistered(nameof(GeneratedCodeRegistry.TryGetContext), TypeOf("Shop.Data.AuditDb")));
        Assert.Null(FindRegistered(nameof(GeneratedCodeRegistry.TryGetContext), TypeOf("Shop.Data.ContextBase")));
    }

    [Fact]
    public void Set_properties_are_initialized_for_every_shape()
    {
        using var db = Create("Shop.Data.ShopDb");
        foreach (var name in new[] { "Customers", "Orders", "Lines", "Tags", "Notes", "Products" })
        {
            var property = db.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
            Assert.NotNull(property.GetValue(db));
        }
    }

    [Fact]
    public void Model_uses_generated_accessors_and_constructors()
    {
        using var db = Create("Shop.Data.ShopDb");
        foreach (var entityType in db.Model.EntityTypes)
        {
            foreach (var property in entityType.ColumnProperties.Where(p => p.ComplexPath.Count == 0))
            {
                Assert.IsAssignableFrom<GeneratedPropertyAccessor>(property.Accessor);
            }

            Assert.Null(entityType.ConstructorBinding.Constructor); // generated factories carry no ConstructorInfo
        }
    }

    [Fact]
    public void Private_and_init_setters_work_through_unsafe_accessors()
    {
        using var db = Create("Shop.Data.ShopDb");
        var customer = Entity(db, "Shop.Domain.Customer");
        var instance = customer.ConstructorBinding.CreateInstance(customer.ConstructorBinding.Parameters.Select(_ => (object?)null).ToArray());

        customer.FindProperty("Id")!.Accessor.SetValue(instance, 42);
        customer.FindProperty("Name")!.Accessor.SetValue(instance, "Ada");
        Assert.Equal(42, customer.FindProperty("Id")!.Accessor.GetValue(instance));
        Assert.Equal("Ada", customer.FindProperty("Name")!.Accessor.GetValue(instance));

        var order = Entity(db, "Shop.Domain.Order");
        var orderInstance = order.ConstructorBinding.CreateInstance([]);
        order.FindProperty("Total")!.Accessor.SetValue(orderInstance, 12.5m);
        Assert.Equal(12.5m, order.FindProperty("Total")!.Accessor.GetValue(orderInstance));
    }

    [Fact]
    public void Backing_fields_and_explicit_fields_are_settable()
    {
        using var db = Create("Shop.Data.ShopDb");
        var note = Entity(db, "Shop.Domain.Note");
        Assert.Empty(note.ConstructorBinding.Parameters); // the private parameterless constructor wins: every member is settable
        var instance = note.ConstructorBinding.CreateInstance([]);
        note.FindProperty("Text")!.Accessor.SetValue(instance, "hello");
        Assert.Equal("hello", note.FindProperty("Text")!.Accessor.GetValue(instance));

        var line = Entity(db, "Shop.Domain.OrderLine");
        var lineInstance = line.ConstructorBinding.CreateInstance([]);
        line.FindProperty("Sku")!.Accessor.SetValue(lineInstance, "SKU-1");
        Assert.Equal("SKU-1", line.FindProperty("Sku")!.Accessor.GetValue(lineInstance));
    }

    [Fact]
    public void Records_bind_their_primary_constructor_case_insensitively()
    {
        using var db = Create("Shop.Data.ShopDb");
        var tag = Entity(db, "Shop.Domain.Tag");
        Assert.Equal(["Id", "Label"], tag.ConstructorBinding.Parameters.Select(p => p.MemberName));
        var instance = tag.ConstructorBinding.CreateInstance([7, "new"]);
        Assert.Equal("new", tag.FindProperty("Label")!.Accessor.GetValue(instance));

        var customer = Entity(db, "Shop.Domain.Customer");
        var address = customer.FindComplexProperty("Address")!.ComplexType;
        Assert.Equal(["Street", "City"], address.ConstructorBinding.Parameters.Select(p => p.MemberName));
        Assert.Equal("Street", address.ConstructorBinding.Parameters[0].ParameterName);
    }

    [Fact]
    public void Struct_complex_types_are_set_in_place()
    {
        using var db = Create("Shop.Data.ShopDb");
        var size = Entity(db, "Shop.Domain.Order").FindComplexProperty("Size")!.ComplexType;
        var boxed = size.ConstructorBinding.CreateInstance([]);
        size.FindProperty("Width")!.Accessor.SetValue(boxed, 3);
        size.FindProperty("Height")!.Accessor.SetValue(boxed, 4);
        Assert.Equal(3, size.FindProperty("Width")!.Accessor.GetValue(boxed));
        Assert.Equal(4, size.FindProperty("Height")!.Accessor.GetValue(boxed));
    }

    [Fact]
    public void Nullability_comes_from_the_compiler()
    {
        using var db = Create("Shop.Data.ShopDb");
        var customer = Entity(db, "Shop.Domain.Customer");
        Assert.False(customer.FindProperty("Name")!.IsNullable);
        Assert.True(customer.FindProperty("Email")!.IsNullable);
        Assert.True(customer.FindComplexProperty("Address")!.ComplexType.FindProperty("PostCode")!.IsNullable);
    }

    [Fact]
    public void Collection_navigations_get_factories_for_each_shape()
    {
        using var db = Create("Shop.Data.ShopDb");
        var order = Activator.CreateInstance(TypeOf("Shop.Domain.Order"))!;
        var list = Collection(db, "Shop.Domain.Customer", "Orders").Create([order]);
        Assert.Single((System.Collections.IList)list);
        Assert.Equal(typeof(List<>), list.GetType().GetGenericTypeDefinition());

        var line = Activator.CreateInstance(TypeOf("Shop.Domain.OrderLine"))!;
        var set = Collection(db, "Shop.Domain.Order", "Lines");
        Assert.Equal(typeof(HashSet<>), set.Create([line]).GetType().GetGenericTypeDefinition());
        Assert.True(set.TryAdd(set.Create([]), line));

        var product = Activator.CreateInstance(TypeOf("Shop.Domain.Catalog+Product"))!;
        var array = Collection(db, "Shop.Domain.Catalog+Product", "Related");
        Assert.True(array.Create([product]).GetType().IsArray);
        Assert.False(array.TryAdd(array.Create([]), product));
    }

    [Fact]
    public void Discovered_configurations_apply_only_to_contexts_that_reach_their_type()
    {
        using var shop = Create("Shop.Data.ShopDb");
        Assert.Equal("clients", Entity(shop, "Shop.Domain.Customer").TableName);
        var notes = Entity(shop, "Shop.Domain.Note");
        Assert.Equal(("notes", "audit"), (notes.TableName, notes.Schema));

        using var audit = Create("Shop.Data.AuditDb");
        Assert.Null(audit.Model.FindEntityType(TypeOf("Shop.Domain.Customer")));
        Assert.Equal("Tags", Entity(audit, "Shop.Domain.Tag").TableName);
    }

    /// <summary>Calls the public TryGetEntity/TryGetContext for a runtime type.</summary>
    private static object? FindRegistered(string method, Type type)
    {
        var arguments = new object?[] { null };
        typeof(GeneratedCodeRegistry).GetMethod(method)!.MakeGenericMethod(type).Invoke(null, arguments);
        return arguments[0];
    }

    private static GeneratedCollectionFactory Collection(MicroContext db, string entity, string navigation)
        => ((GeneratedPropertyAccessor)Entity(db, entity).Navigations.Single(n => n.Name == navigation).Accessor).Collection!;
}
