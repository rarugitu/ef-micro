namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>M-3 with the generator: a computed get-only property is not mapped, the entity round-trips.</summary>
public abstract class ComputedPropertyRoundTripTests(ModelFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Computed_property_is_not_a_column()
    {
        await using var db = new MfPeopleDb(fixture.Options<MfPeopleDb>());
        var last = "L" + Guid.NewGuid().ToString("N")[..10];

        Assert.Null(db.Model.GetEntityType(typeof(MfComputedPerson)).FindProperty(nameof(MfComputedPerson.FullName)));
        await db.People.InsertAsync(new MfComputedPerson { First = "Ada", Last = last }, Ct);

        var read = await db.People.SingleAsync(p => p.Last == last, Ct);
        Assert.Equal("Ada " + last, read.FullName);
    }
}

[Collection(PostgreSqlModelCollection.Name)]
public sealed class PostgreSqlComputedPropertyRoundTripTests(PostgreSqlModelFixture fixture) : ComputedPropertyRoundTripTests(fixture);

[Collection(SqlServerModelCollection.Name)]
public sealed class SqlServerComputedPropertyRoundTripTests(SqlServerModelFixture fixture) : ComputedPropertyRoundTripTests(fixture);

public class MfComputedPerson
{
    public int Id { get; set; }

    public required string First { get; set; }

    public required string Last { get; set; }

    public string FullName => First + " " + Last;
}

public sealed class MfPeopleDb(MicroContextOptions<MfPeopleDb> options) : MicroContext(options)
{
    public MicroSet<MfComputedPerson> People { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<MfComputedPerson>().ToTable("mf_people");
}
