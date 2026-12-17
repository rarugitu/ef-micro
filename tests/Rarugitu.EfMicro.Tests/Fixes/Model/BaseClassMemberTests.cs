using static Rarugitu.EfMicro.Tests.Fixes.Model.ModelFixHelpers;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>
/// M-4 (reflection path, this project has no generator): private setters, get-only auto-properties and inherited
/// setters declared on base classes are found through the declaring type; private sets on a base context are mapped.
/// </summary>
public class BaseClassMemberTests
{
    private static void AssertRoundTrip(MicroContext db, Type entity, string name, object value)
    {
        var entityType = db.Model.GetEntityType(entity);
        var property = entityType.FindProperty(name)!;
        var instance = entityType.ConstructorBinding.CreateInstance(entityType.ConstructorBinding.Parameters.Select(_ => (object?)null).ToArray());

        Assert.True(property.Accessor.CanSet);
        for (var i = 0; i < 4; i++)
        {
            // Several calls: the reflection accessor compiles a delegate after the first few.
            property.Accessor.SetValue(instance, value);
            Assert.Equal(value, property.Accessor.GetValue(instance));
        }
    }

    [Fact]
    public void Private_setter_on_a_generic_base_class()
    {
        using var db = new MfBaseMembersDb(Options());

        Assert.Equal(["Id"], db.Entity<MfGenericPrivateSetInvoice>().PrimaryKey!.Properties.Select(p => p.Name));
        AssertRoundTrip(db, typeof(MfGenericPrivateSetInvoice), "Id", 42);
        AssertRoundTrip(db, typeof(MfGenericPrivateSetInvoice), "Code", "C-1");
    }

    [Fact]
    public void Get_only_auto_property_on_a_generic_base_class()
    {
        using var db = new MfBaseMembersDb(Options());

        AssertRoundTrip(db, typeof(MfGenericGetOnlyInvoice), "Id", 7L);
    }

    [Fact]
    public void Private_setter_and_get_only_property_on_a_non_generic_base_class()
    {
        using var db = new MfBaseMembersDb(Options());

        AssertRoundTrip(db, typeof(MfPlainBaseInvoice), "Id", 5);
        AssertRoundTrip(db, typeof(MfPlainBaseInvoice), "CreatedBy", "ada");
    }

    [Fact]
    public void Override_that_redeclares_only_the_getter_uses_the_inherited_setter()
    {
        using var db = new MfBaseMembersDb(Options());

        AssertRoundTrip(db, typeof(MfGetterOverrideInvoice), "Version", 3);
    }

    [Fact]
    public void Private_set_on_a_base_context_is_mapped_and_initialized()
    {
        using var db = new MfDerivedSetsDb(Options());

        Assert.Equal("Secrets", db.Entity<MfSecret>().TableName);
        Assert.NotNull(db.SecretsOfBase);
    }
}

public abstract class MfEntityBase<TKey>
{
    public TKey Id { get; private set; } = default!;
}

public class MfGenericPrivateSetInvoice : MfEntityBase<int>
{
    public string Code { get; private set; } = "";
}

public abstract class MfGetOnlyBase<TKey>
{
    public TKey Id { get; } = default!;
}

public class MfGenericGetOnlyInvoice : MfGetOnlyBase<long>
{
    public string? Note { get; set; }
}

public abstract class MfPlainBase
{
    public int Id { get; private set; }

    public string CreatedBy { get; } = "";
}

public class MfPlainBaseInvoice : MfPlainBase
{
    public decimal Amount { get; set; }
}

public abstract class MfVersionedBase
{
    public int Id { get; set; }

    public virtual int Version { get; set; }
}

public class MfGetterOverrideInvoice : MfVersionedBase
{
    public override int Version => base.Version;
}

public sealed class MfBaseMembersDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<MfGenericPrivateSetInvoice> PrivateSetInvoices { get; set; } = null!;

    public MicroSet<MfGenericGetOnlyInvoice> GetOnlyInvoices { get; set; } = null!;

    public MicroSet<MfPlainBaseInvoice> PlainInvoices { get; set; } = null!;

    public MicroSet<MfGetterOverrideInvoice> OverrideInvoices { get; set; } = null!;
}

public class MfSecret
{
    public int Id { get; set; }
}

public abstract class MfBaseSetsDb(MicroContextOptions options) : MicroContext(options)
{
    private MicroSet<MfSecret> Secrets { get; set; } = null!;

    public object SecretsOfBase => Secrets;
}

public sealed class MfDerivedSetsDb(MicroContextOptions options) : MfBaseSetsDb(options);
