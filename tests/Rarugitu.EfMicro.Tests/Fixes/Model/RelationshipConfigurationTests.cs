using System.ComponentModel.DataAnnotations.Schema;
using static Rarugitu.EfMicro.Tests.Fixes.Model.ModelFixHelpers;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>
/// REL-1, MAP-3: configuring a relationship again, from either end, continues the first configuration, so the later call
/// wins; foreign keys whose pairing with the principal key is not known are model errors.
/// </summary>
public class RelationshipConfigurationTests
{
    public static TheoryData<string, Action<ModelBuilder>> ConfiguredTwice => new()
    {
        {
            "convention, then the key from the dependent",
            b =>
            {
                b.Entity<MfRelCustomer>().HasMany(c => c.Orders).WithOne(o => o.Customer);
                b.Entity<MfRelOrder>().HasOne(o => o.Customer).WithMany(c => c.Orders).HasForeignKey(o => o.BuyerId);
            }
        },
        {
            "convention, then the key from the principal",
            b =>
            {
                b.Entity<MfRelOrder>().HasOne(o => o.Customer).WithMany(c => c.Orders);
                b.Entity<MfRelCustomer>().HasMany(c => c.Orders).WithOne(o => o.Customer).HasForeignKey(o => o.BuyerId);
            }
        },
        {
            "two keys",
            b =>
            {
                b.Entity<MfRelCustomer>().HasMany(c => c.Orders).WithOne(o => o.Customer).HasForeignKey(o => o.CustomerId);
                b.Entity<MfRelOrder>().HasOne(o => o.Customer).WithMany(c => c.Orders).HasForeignKey(o => o.BuyerId);
            }
        },
        {
            "the first call names one navigation",
            b =>
            {
                b.Entity<MfRelOrder>().HasOne(o => o.Customer).WithMany().HasForeignKey(o => o.BuyerId);
                b.Entity<MfRelCustomer>().HasMany(c => c.Orders).WithOne(o => o.Customer);
            }
        },
        {
            "the last call joins two configurations",
            b =>
            {
                b.Entity<MfRelOrder>().HasOne(o => o.Customer).WithMany();
                b.Entity<MfRelCustomer>().HasMany(c => c.Orders).WithOne().HasForeignKey(o => o.BuyerId);
                b.Entity<MfRelOrder>().HasOne(o => o.Customer).WithMany(c => c.Orders);
            }
        },
        {
            "a configuration class, then OnModelCreating",
            b =>
            {
                b.ApplyConfiguration(new MfRelOrderConfiguration());
                b.Entity<MfRelOrder>().HasOne(o => o.Customer).WithMany(c => c.Orders).HasForeignKey(o => o.BuyerId);
            }
        },
    };

    [Theory]
    [MemberData(nameof(ConfiguredTwice), DisableDiscoveryEnumeration = true)]
    public void A_later_configuration_of_a_relationship_continues_the_first(string shape, Action<ModelBuilder> configure)
    {
        var db = BuildModel(configure);
        var order = db.GetEntityType(typeof(MfRelOrder));

        var foreignKey = Assert.Single(order.ForeignKeys);
        Assert.Equal(["BuyerId"], foreignKey.Properties.Select(p => p.Name));
        Assert.Same(foreignKey, order.FindNavigation("Customer")!.ForeignKey);
        Assert.Same(foreignKey, db.GetEntityType(typeof(MfRelCustomer)).FindNavigation("Orders")!.ForeignKey);
    }

    [Fact]
    public void A_later_IsRequired_wins()
    {
        var db = BuildModel(b =>
        {
            b.Entity<MfRelCustomer>().HasMany(c => c.Orders).WithOne(o => o.Customer).HasForeignKey(o => o.BuyerId);
            b.Entity<MfRelOrder>().HasOne(o => o.Customer).WithMany(c => c.Orders).HasForeignKey(o => o.BuyerId).IsRequired(false);
        });

        Assert.False(Assert.Single(db.GetEntityType(typeof(MfRelOrder)).ForeignKeys).IsRequired);
    }

    [Fact]
    public void A_one_to_one_relationship_can_be_configured_from_both_ends()
    {
        var db = BuildModel(b =>
        {
            b.Entity<MfRelUser>().HasOne(u => u.Profile).WithOne(p => p.User).HasForeignKey<MfRelProfile>(p => p.UserId);
            b.Entity<MfRelProfile>().HasOne(p => p.User).WithOne(u => u.Profile).HasForeignKey<MfRelProfile>(p => p.OwnerId);
        });
        Assert.Equal(["OwnerId"], Assert.Single(db.GetEntityType(typeof(MfRelProfile)).ForeignKeys).Properties.Select(p => p.Name));

        var other = BuildModel(b =>
        {
            b.Entity<MfRelUser>().HasOne(u => u.Profile).WithOne(p => p.User).HasForeignKey<MfRelProfile>(p => p.UserId);
            b.Entity<MfRelProfile>().HasOne(p => p.User).WithOne(u => u.Profile).HasForeignKey<MfRelUser>(u => u.ProfileId);
        });
        Assert.Empty(other.GetEntityType(typeof(MfRelProfile)).ForeignKeys);
        Assert.Equal(["ProfileId"], Assert.Single(other.GetEntityType(typeof(MfRelUser)).ForeignKeys).Properties.Select(p => p.Name));
    }

    [Fact]
    public void A_self_reference_configured_from_both_ends_follows_the_later_call()
    {
        var db = BuildModel(b =>
        {
            b.Entity<MfRelStep>().HasOne(s => s.Next).WithOne(s => s.Previous).HasForeignKey<MfRelStep>(s => s.NextId);
            b.Entity<MfRelStep>().HasOne(s => s.Previous).WithOne(s => s.Next).HasForeignKey<MfRelStep>(s => s.PreviousId);
        });

        var foreignKey = Assert.Single(db.GetEntityType(typeof(MfRelStep)).ForeignKeys);
        Assert.Equal(["PreviousId"], foreignKey.Properties.Select(p => p.Name));
        Assert.Equal("Previous", foreignKey.DependentToPrincipal!.Name);
    }

    [Fact]
    public void Relationships_without_a_common_navigation_stay_separate()
    {
        var db = BuildModel(b =>
        {
            b.Entity<MfRelOrder>().HasOne(o => o.Customer).WithMany();
            b.Entity<MfRelCustomer>().HasMany(c => c.Orders).WithOne().HasForeignKey(o => o.BuyerId);
        });

        Assert.Equal(["CustomerId"], db.GetEntityType(typeof(MfRelOrder)).FindNavigation("Customer")!.ForeignKey.Properties.Select(p => p.Name));
        Assert.Equal(["BuyerId"], db.GetEntityType(typeof(MfRelCustomer)).FindNavigation("Orders")!.ForeignKey.Properties.Select(p => p.Name));
    }

    [Fact]
    public void A_navigation_paired_with_two_inverses_is_an_error()
    {
        var message = ModelError(b =>
        {
            b.Entity<MfRelOrder>().HasOne(x => x.Customer).WithMany(c => c.Orders).HasForeignKey(x => x.CustomerId);
            b.Entity<MfRelOrder>().HasOne(x => x.Customer).WithMany(c => c.OtherOrders).HasForeignKey(x => x.BuyerId);
        });

        Assert.Contains("The navigation 'MfRelOrder.Customer' is configured in two relationships, one of them with the inverse 'MfRelCustomer.Orders'", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Several_properties_annotated_for_one_navigation_are_an_error()
    {
        var message = ModelError(b => b.Entity<MfRelAnnotatedLine>());

        Assert.Contains("Several properties of 'MfRelAnnotatedLine' (HeadNo, HeadTenant) have [ForeignKey(\"Head\")]", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_composite_key_annotated_on_the_navigation_is_paired_in_its_order()
    {
        var db = BuildModel(b => b.Entity<MfRelLine>());

        Assert.Equal(["HeadTenant", "HeadNo"], Assert.Single(db.GetEntityType(typeof(MfRelLine)).ForeignKeys).Properties.Select(p => p.Name));
    }

    [Fact]
    public void A_convention_match_in_another_foreign_key_names_that_key()
    {
        var message = ModelError(b => b.Entity<MfRelTenantLine>());

        Assert.Contains(
            "(navigation 'MfRelTenantLine.Tenant') has no foreign key property. EF Micro requires an explicit FK property (no shadow FKs, REL-1): "
            + "'MfRelTenantLine.TenantId' matches by name but belongs to the foreign key (TenantId, HeadNo) of the relationship to 'MfRelHead'",
            message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("add 'TenantId'", message, StringComparison.Ordinal);
    }
}

public class MfRelCustomer
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public List<MfRelOrder> Orders { get; set; } = [];

    [NotMapped]
    public List<MfRelOrder> OtherOrders { get; set; } = [];
}

public class MfRelOrder
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public int BuyerId { get; set; }

    public MfRelCustomer? Customer { get; set; }
}

public sealed class MfRelOrderConfiguration : IEntityTypeConfiguration<MfRelOrder>
{
    public void Configure(EntityTypeBuilder<MfRelOrder> builder)
        => builder.HasOne(o => o.Customer).WithMany(c => c.Orders).HasForeignKey(o => o.CustomerId);
}

public class MfRelUser
{
    public int Id { get; set; }

    public int ProfileId { get; set; }

    public MfRelProfile? Profile { get; set; }
}

public class MfRelProfile
{
    public int Id { get; set; }

    public int UserId { get; set; }

    public int OwnerId { get; set; }

    public MfRelUser? User { get; set; }
}

public class MfRelStep
{
    public int Id { get; set; }

    public int? NextId { get; set; }

    public int? PreviousId { get; set; }

    public MfRelStep? Next { get; set; }

    public MfRelStep? Previous { get; set; }
}

[PrimaryKey(nameof(Tenant), nameof(No))]
public class MfRelHead
{
    public int Tenant { get; set; }

    public int No { get; set; }
}

public class MfRelTenant
{
    public int Id { get; set; }
}

public class MfRelAnnotatedLine
{
    public int Id { get; set; }

    [ForeignKey("Head")]
    [Column(Order = 2)]
    public int HeadNo { get; set; }

    [ForeignKey("Head")]
    [Column(Order = 1)]
    public int HeadTenant { get; set; }

    public MfRelHead? Head { get; set; }
}

public class MfRelLine
{
    public int Id { get; set; }

    public int HeadNo { get; set; }

    public int HeadTenant { get; set; }

    [ForeignKey("HeadTenant,HeadNo")]
    public MfRelHead? Head { get; set; }
}

public class MfRelTenantLine
{
    public int Id { get; set; }

    public int TenantId { get; set; }

    public int HeadNo { get; set; }

    [ForeignKey("TenantId,HeadNo")]
    public MfRelHead? Head { get; set; }

    public MfRelTenant? Tenant { get; set; }
}
