using System.Reflection;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Generator.Tests.Fixes.Gen;

/// <summary>
/// S-2 and G-4: which <c>IEntityTypeConfiguration&lt;T&gt;</c> classes the generator applies to which context, and that a
/// configuration never runs twice.
/// </summary>
public sealed class GenConfigurationApplicationTests
{
    private const string Domain = """
        using Rarugitu.EfMicro;

        namespace GenS2
        {
            public class Order
            {
                public int Id { get; set; }

                public bool IsArchived { get; set; }

                public string? InternalNote { get; set; }
            }

            public class Product
            {
                public int Id { get; set; }

                public string Name { get; set; } = "";
            }

            public sealed class ShopOrderConfiguration : IEntityTypeConfiguration<Order>
            {
                public static int Calls;

                public void Configure(EntityTypeBuilder<Order> builder)
                {
                    Calls++;
                    builder.ToTable("orders");
                }
            }

            public sealed class ArchiveOrderConfiguration : IEntityTypeConfiguration<Order>
            {
                public static int Calls;

                public void Configure(EntityTypeBuilder<Order> builder)
                {
                    Calls++;
                    builder.ToTable("orders_archive");
                    builder.Ignore(o => o.InternalNote);
                    builder.HasQueryFilter(o => o.IsArchived);
                }
            }

            public sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
            {
                public static int Calls;

                public void Configure(EntityTypeBuilder<Product> builder)
                {
                    Calls++;
                    builder.ToTable("products_cfg");
                }
            }
        }
        """;

    private static Assembly Compile(string contexts) => GeneratorHarness.CompileAndLoad(Domain, contexts);

    private static MicroContext Create(Assembly assembly, string name, params Type[] typeArguments)
    {
        var type = assembly.GetType(name, throwOnError: true)!;
        if (typeArguments.Length > 0)
        {
            type = type.MakeGenericType(typeArguments);
        }

        return (MicroContext)Activator.CreateInstance(type, nonPublic: true)!;
    }

    private static IEntityType Entity(MicroContext context, string name) => context.Model.GetEntityType(context.GetType().Assembly.GetType(name, throwOnError: true)!);

    private static int Calls(Assembly assembly, string configuration) => (int)assembly.GetType(configuration, throwOnError: true)!.GetField("Calls")!.GetValue(null)!;

    private static void AssertShopOrder(MicroContext shop)
    {
        var order = Entity(shop, "GenS2.Order");
        Assert.Equal("orders", order.TableName);
        Assert.Empty(order.QueryFilters);
        Assert.NotNull(order.FindProperty("InternalNote"));
    }

    private static void AssertArchiveOrder(MicroContext archive)
    {
        var order = Entity(archive, "GenS2.Order");
        Assert.Equal("orders_archive", order.TableName);
        Assert.Single(order.QueryFilters);
        Assert.Null(order.FindProperty("InternalNote"));
    }

    [Theory]
    [InlineData("modelBuilder.ApplyConfiguration(new ShopOrderConfiguration());", "modelBuilder.ApplyConfiguration(new ArchiveOrderConfiguration());")]
    [InlineData("var c = new ShopOrderConfiguration(); modelBuilder.ApplyConfiguration(c);", "IEntityTypeConfiguration<Order> c = new ArchiveOrderConfiguration(); modelBuilder.ApplyConfiguration(c);")]
    [InlineData("modelBuilder.ApplyConfiguration(Field);", "modelBuilder.ApplyConfiguration(Create());")]
    [InlineData("modelBuilder.ApplyConfiguration<Order>(new ShopOrderConfiguration());", "new ArchiveOrderConfiguration().Configure(modelBuilder.Entity<Order>());")]
    [InlineData("Helper.Apply(modelBuilder);", "modelBuilder.ApplyArchive();")]
    public void Repro_A_each_context_gets_only_the_configuration_it_applies(string shop, string archive)
    {
        var assembly = Compile($$"""
            using Rarugitu.EfMicro;

            namespace GenS2
            {
                public sealed class ShopDb : MicroContext
                {
                    private static readonly ShopOrderConfiguration Field = new();

                    public MicroSet<Order> Orders { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");

                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        {{shop}}
                    }
                }

                public sealed class ArchiveDb : MicroContext
                {
                    public MicroSet<Order> Orders { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");

                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        {{archive}}
                    }

                    private static IEntityTypeConfiguration<Order> Create() => new ArchiveOrderConfiguration();
                }

                internal static class Helper
                {
                    public static void Apply(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new ShopOrderConfiguration());

                    public static ModelBuilder ApplyArchive(this ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new ArchiveOrderConfiguration());
                }
            }
            """);

        using (var shopDb = Create(assembly, "GenS2.ShopDb"))
        {
            AssertShopOrder(shopDb);
        }

        using (var archiveDb = Create(assembly, "GenS2.ArchiveDb"))
        {
            AssertArchiveOrder(archiveDb);
        }

        Assert.Equal(1, Calls(assembly, "GenS2.ShopOrderConfiguration"));
        Assert.Equal(1, Calls(assembly, "GenS2.ArchiveOrderConfiguration"));
    }

    [Fact]
    public void Configuration_applied_in_a_base_context_is_not_applied_again()
    {
        var assembly = Compile("""
            using Rarugitu.EfMicro;

            namespace GenS2
            {
                public abstract class ShopBase : MicroContext
                {
                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");

                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        var configuration = new ShopOrderConfiguration();
                        modelBuilder.ApplyConfiguration(configuration);
                    }
                }

                public sealed class ShopDb : ShopBase
                {
                    public MicroSet<Order> Orders { get; set; } = null!;
                }
            }
            """);

        using var shopDb = Create(assembly, "GenS2.ShopDb");
        AssertShopOrder(shopDb);
        Assert.Equal(1, Calls(assembly, "GenS2.ShopOrderConfiguration"));
        Assert.Equal(0, Calls(assembly, "GenS2.ArchiveOrderConfiguration"));
    }

    [Fact]
    public void A_configuration_the_generator_cannot_see_being_applied_runs_once()
    {
        // Applied through a delegate: no syntax the generator can follow. The generator auto-applies the class and
        // OnModelCreating applies it again; the model builder skips the repeat (G-4).
        var assembly = Compile("""
            using System;
            using Rarugitu.EfMicro;

            namespace GenS2
            {
                internal static class Hooks
                {
                    public static readonly Func<ModelBuilder, ModelBuilder> Apply = b => b.ApplyConfiguration(new ProductConfiguration());
                }

                public sealed class ProductDb : MicroContext
                {
                    public MicroSet<Product> Products { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");

                    protected override void OnModelCreating(ModelBuilder modelBuilder) => Hooks.Apply(modelBuilder);
                }
            }
            """);

        using var db = Create(assembly, "GenS2.ProductDb");
        Assert.Equal("products_cfg", Entity(db, "GenS2.Product").TableName);
        Assert.Equal(1, Calls(assembly, "GenS2.ProductConfiguration"));
    }

    [Fact]
    public void Repro_B_generic_context_gets_its_configurations()
    {
        var assembly = Compile("""
            using Rarugitu.EfMicro;

            namespace GenS2
            {
                public class GenericDb<T> : MicroContext
                {
                    public MicroSet<Product> Products { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
                }
            }
            """);

        using var db = Create(assembly, "GenS2.GenericDb`1", typeof(int));
        Assert.Equal("products_cfg", Entity(db, "GenS2.Product").TableName);
    }

    [Fact]
    public void Repro_B_context_with_a_private_nested_entity_set_gets_its_configurations()
    {
        var assembly = Compile("""
            using Rarugitu.EfMicro;

            namespace GenS2
            {
                public sealed class HiddenDb : MicroContext
                {
                    public MicroSet<Product> Products { get; set; } = null!;

                    private MicroSet<Secret> Secrets { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");

                    private sealed class Secret
                    {
                        public int Id { get; set; }
                    }
                }
            }
            """);

        using var db = Create(assembly, "GenS2.HiddenDb");
        Assert.Equal("products_cfg", Entity(db, "GenS2.Product").TableName);
        Assert.Equal(2, db.Model.EntityTypes.Count);
    }

    [Fact]
    public void Private_nested_context_gets_its_configurations()
    {
        var assembly = Compile("""
            using Rarugitu.EfMicro;

            namespace GenS2
            {
                public static class Outer
                {
                    private sealed class NestedDb : MicroContext
                    {
                        public MicroSet<Product> Products { get; set; } = null!;

                        protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
                    }
                }
            }
            """);

        using var db = Create(assembly, "GenS2.Outer+NestedDb");
        Assert.Equal("products_cfg", Entity(db, "GenS2.Product").TableName);
    }

    [Fact]
    public void Several_configurations_of_one_entity_apply_in_ordinal_order_of_their_full_names()
    {
        var assembly = Compile("""
            using Rarugitu.EfMicro;

            namespace GenS2
            {
                public sealed class ProductDb : MicroContext
                {
                    public MicroSet<Product> Products { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
                }

                public sealed class ZProductConfiguration : IEntityTypeConfiguration<Product>
                {
                    public void Configure(EntityTypeBuilder<Product> builder) => builder.ToTable("z_products");
                }
            }
            """);

        // GenS2.ProductConfiguration < GenS2.ZProductConfiguration (ordinal): the last one wins.
        using var db = Create(assembly, "GenS2.ProductDb");
        Assert.Equal("z_products", Entity(db, "GenS2.Product").TableName);
        Assert.Equal(1, Calls(assembly, "GenS2.ProductConfiguration"));
    }

    [Fact]
    public void A_class_configuring_two_entities_is_skipped_only_for_the_one_applied_by_hand()
    {
        var assembly = Compile("""
            using Rarugitu.EfMicro;

            namespace GenS2
            {
                public sealed class BothConfiguration : IEntityTypeConfiguration<Order>, IEntityTypeConfiguration<Product>
                {
                    public static int OrderCalls;

                    public void Configure(EntityTypeBuilder<Order> builder)
                    {
                        OrderCalls++;
                        builder.ToTable("both_orders");
                    }

                    public void Configure(EntityTypeBuilder<Product> builder) => builder.ToTable("both_products");
                }

                public sealed class BothDb : MicroContext
                {
                    public MicroSet<Order> Orders { get; set; } = null!;

                    public MicroSet<Product> Products { get; set; } = null!;

                    protected override void OnConfiguring(MicroContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");

                    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration<Order>(new BothConfiguration());
                }
            }
            """);

        using var db = Create(assembly, "GenS2.BothDb");
        Assert.Equal("both_orders", Entity(db, "GenS2.Order").TableName);
        // Both classes configure Product; GenS2.BothConfiguration < GenS2.ProductConfiguration (ordinal), so the last one wins.
        Assert.Equal("products_cfg", Entity(db, "GenS2.Product").TableName);
        Assert.Equal(1, (int)assembly.GetType("GenS2.BothConfiguration")!.GetField("OrderCalls")!.GetValue(null)!);
    }
}
