namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>
/// M-4 with the generator: a key with a private setter on a generic base class and a getter-only override round-trip
/// (the generator leaves members of generic base classes to the runtime's reflection, which now finds them).
/// </summary>
public abstract class BaseClassMemberRoundTripTests(ModelFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Insert_and_read_an_entity_whose_key_has_a_private_setter_on_a_generic_base()
    {
        await using var db = new MfInvoiceDb(fixture.Options<MfInvoiceDb>());
        var code = "inv-" + Guid.NewGuid().ToString("N")[..10];
        var invoice = new MfInvoice { Code = code };
        invoice.Bump();

        await db.Invoices.InsertAsync(invoice, Ct);
        Assert.NotEqual(0, invoice.Id);

        var read = await db.Invoices.SingleAsync(i => i.Code == code, Ct);
        Assert.Equal(invoice.Id, read.Id);
        Assert.Equal(1, read.Version);
        Assert.Equal(code, (await db.Invoices.FindAsync([invoice.Id], Ct))!.Code);
    }
}

[Collection(PostgreSqlModelCollection.Name)]
public sealed class PostgreSqlBaseClassMemberRoundTripTests(PostgreSqlModelFixture fixture) : BaseClassMemberRoundTripTests(fixture);

[Collection(SqlServerModelCollection.Name)]
public sealed class SqlServerBaseClassMemberRoundTripTests(SqlServerModelFixture fixture) : BaseClassMemberRoundTripTests(fixture);

public abstract class MfIntEntityBase<TKey>
{
    public TKey Id { get; private set; } = default!;
}

public abstract class MfIntVersioned<TKey> : MfIntEntityBase<TKey>
{
    public virtual int Version { get; set; }

    public void Bump() => Version++;
}

public class MfInvoice : MfIntVersioned<int>
{
    public required string Code { get; set; }

    public override int Version => base.Version;
}

public sealed class MfInvoiceDb(MicroContextOptions<MfInvoiceDb> options) : MicroContext(options)
{
    public MicroSet<MfInvoice> Invoices { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<MfInvoice>().ToTable("mf_invoices");
}
