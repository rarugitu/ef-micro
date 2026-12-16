using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Tests;

/// <summary>Model building by convention, attributes and Fluent API (MAP-1..MAP-10, VAL-1..VAL-4).</summary>
public class ModelConventionTests
{
    private readonly ShopContext _db = Contexts.SqlServer();

    [Fact]
    public void Table_names_come_from_set_properties_then_type_names()
    {
        Assert.Equal("Customers", _db.Entity<Customer>().TableName);
        Assert.Equal("Payments", _db.Entity<Payment>().TableName);
        Assert.Equal("sales_summary", _db.Entity<SalesSummary>().TableName);
        Assert.True(_db.Entity<SalesSummary>().IsView);
    }

    [Fact]
    public void Keys_are_discovered_by_convention_and_attributes()
    {
        Assert.Equal(["Id"], _db.Entity<Customer>().PrimaryKey!.Properties.Select(p => p.Name));
        Assert.Equal(["ProductId"], _db.Entity<Product>().PrimaryKey!.Properties.Select(p => p.Name));
        Assert.Equal(["ProductId", "Tag"], _db.Entity<ProductTag>().PrimaryKey!.Properties.Select(p => p.Name));
        Assert.True(_db.Entity<SalesSummary>().IsKeyless);
    }

    [Fact]
    public void Integer_keys_are_identity_and_guid_keys_are_client_generated()
    {
        Assert.Equal(ValueGenerated.OnAdd, _db.Property<Customer>("Id").ValueGenerated);
        Assert.False(_db.Property<Customer>("Id").IsClientGenerated);
        Assert.True(_db.Property<Payment>("Id").IsClientGenerated);
        Assert.Equal(ValueGenerated.Never, _db.Property<ProductTag>("ProductId").ValueGenerated);
    }

    [Fact]
    public void Foreign_key_is_discovered_from_navigation_name()
    {
        var foreignKey = Assert.Single(_db.Entity<Order>().ForeignKeys);
        Assert.Equal(["CustomerId"], foreignKey.Properties.Select(p => p.Name));
        Assert.Same(_db.Entity<Customer>(), foreignKey.PrincipalEntityType);
        Assert.True(foreignKey.IsRequired);
        Assert.NotNull(_db.Entity<Customer>().FindNavigation("Orders"));
    }

    [Fact]
    public void Complex_type_columns_are_prefixed_and_nullability_follows_annotations()
    {
        var city = _db.Entity<Customer>().ColumnProperties.Single(p => p.ColumnName == "Address_City");
        var postCode = _db.Entity<Customer>().ColumnProperties.Single(p => p.ColumnName == "Address_PostCode");

        Assert.False(city.IsNullable);
        Assert.True(postCode.IsNullable);
        Assert.Equal("Address", Assert.Single(city.ComplexPath).Name);
    }

    [Fact]
    public void Attributes_configure_columns()
    {
        Assert.Equal("product_name", _db.Property<Product>("Name").ColumnName);
        Assert.Equal("decimal(10,3)", _db.Property<Product>("Price").TypeMapping.StoreType);
        Assert.Equal("nvarchar(100)", _db.Property<Customer>("Name").TypeMapping.StoreType);
        Assert.Equal("nvarchar(max)", _db.Property<Customer>("Email").TypeMapping.StoreType);
        Assert.Equal("nvarchar(450)", _db.Property<ProductTag>("Tag").TypeMapping.StoreType);
    }

    [Fact]
    public void Enum_converted_to_string_uses_a_string_column()
    {
        var status = _db.Property<Order>("Status");

        Assert.Equal("nvarchar(20)", status.TypeMapping.StoreType);
        Assert.Equal("Paid", status.TypeMapping.ToProviderValue(OrderStatus.Paid));
        Assert.Equal(OrderStatus.Shipped, status.TypeMapping.FromProviderValue("Shipped"));
    }

    [Fact]
    public void Records_bind_to_their_constructor()
    {
        var binding = _db.Entity<Invoice>().ConstructorBinding;

        Assert.Equal(["Id", "Number", "Amount"], binding.Parameters.Select(p => p.MemberName));
        var invoice = (Invoice)binding.CreateInstance([1, "INV-1", 9.5m]);
        Assert.Equal(new Invoice(1, "INV-1", 9.5m), invoice);
    }

    [Fact]
    public void Snake_case_rewrites_tables_columns_and_complex_columns()
    {
        using var db = Contexts.NpgsqlSnakeCase();

        Assert.Equal("product_tags", db.Entity<ProductTag>().TableName);
        Assert.Equal("address_post_code", db.Entity<Customer>().ColumnProperties.Single(p => p.Name == "PostCode").ColumnName);
        Assert.Equal("product_name", db.Property<Product>("Name").ColumnName);
    }

    [Fact]
    public void Model_is_built_once_per_context_type()
    {
        using var other = Contexts.SqlServer();

        Assert.Same(_db.Model, other.Model);
    }

    [Fact]
    public void MicroSet_properties_are_initialized()
    {
        Assert.NotNull(_db.Customers);
        Assert.NotNull(_db.Products);
        Assert.NotNull(_db.Payments);
    }

    [Fact]
    public void Model_wide_conversions_apply_to_every_property_of_a_type()
    {
        using var db = new ConventionContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);

        var mapping = db.Property<Shipment>("Kind").TypeMapping;
        Assert.Equal("text", mapping.StoreType);
        Assert.Equal("Express", mapping.ToProviderValue(ShipmentKind.Express));
    }

    public enum ShipmentKind
    {
        Standard,
        Express,
    }

    public class Shipment
    {
        public int Id { get; set; }

        public ShipmentKind Kind { get; set; }
    }

    private sealed class ConventionContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Shipment> Shipments { get; set; } = null!;

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
            => configurationBuilder.Properties<ShipmentKind>().HaveConversion<string>();
    }
}
