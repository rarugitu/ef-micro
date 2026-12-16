using System.ComponentModel.DataAnnotations.Schema;

namespace Rarugitu.EfMicro.Tests;

/// <summary>[Table] precedence (MAP-2): Fluent API wins, then [Table] verbatim, then the naming convention.</summary>
public class TableAttributeTests
{
    [Table("legacy_widgets", Schema = "inventory")]
    public class Widget
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    [Table("BlueGadgets")]
    public class Gadget
    {
        public int Id { get; set; }
    }

    public class PlainThing
    {
        public int Id { get; set; }
    }

    public class TableContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Widget> Widgets { get; set; } = null!;
        public MicroSet<Gadget> Gadgets { get; set; } = null!;
        public MicroSet<PlainThing> PlainThings { get; set; } = null!;
    }

    public class FluentOverrideContext(MicroContextOptions options) : MicroContext(options)
    {
        public MicroSet<Widget> Widgets { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Widget>().ToTable("fluent_widgets", "fluent");
    }

    [Fact]
    [Trait("Requirement", "MAP-2")]
    public void Table_attribute_beats_the_set_property_name()
    {
        using var db = new TableContext(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

        Assert.Equal("legacy_widgets", db.Entity<Widget>().TableName);
        Assert.Equal("inventory", db.Entity<Widget>().Schema);
        Assert.Equal("BlueGadgets", db.Entity<Gadget>().TableName);
        Assert.Equal("PlainThings", db.Entity<PlainThing>().TableName);
        Assert.Contains("FROM [inventory].[legacy_widgets] AS", db.Widgets.ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "MAP-4")]
    public void Table_attribute_names_are_not_rewritten_by_the_naming_convention()
    {
        using var db = new TableContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").UseSnakeCaseNamingConvention().Options);

        Assert.Equal("BlueGadgets", db.Entity<Gadget>().TableName);
        Assert.Equal("plain_things", db.Entity<PlainThing>().TableName);
        Assert.Contains("FROM \"BlueGadgets\" AS", db.Gadgets.ToQueryString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "MAP-3")]
    public void Fluent_ToTable_beats_the_table_attribute()
    {
        using var db = new FluentOverrideContext(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

        Assert.Equal("fluent_widgets", db.Entity<Widget>().TableName);
        Assert.Equal("fluent", db.Entity<Widget>().Schema);
    }
}
