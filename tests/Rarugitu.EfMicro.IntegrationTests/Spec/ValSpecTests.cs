using System.Data.Common;
using System.Globalization;
using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

/// <summary>
/// VAL: value objects and converters. Seed people: 1 Ann (Kraków, office HQ/3, 1000.00, Happy, VIP),
/// 2 Ben (Oslo, no office, 2500.50, Sad), 3 Cid (Gdańsk, office Dock/0, 1000.00, Neutral). Pets: Rex, Tom (Ann), Kit (Cid).
/// </summary>
public abstract class ValSpecTests(SpecFixture fixture) : SpecTestBase(fixture)
{
    private static readonly Guid AnnRef = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301");

    private static IQueryable<Person> Seeded(ValueDb db) => db.People.Where(p => p.Name == "Ann" || p.Name == "Ben" || p.Name == "Cid");

    private static string[] Names(IEnumerable<Person> people) => [.. people.Select(p => p.Name).Order(StringComparer.Ordinal)];

    private static Person NewPerson(string name, OfficeDesk? office = null) => new()
    {
        Name = name,
        HomeAddress = new PostalAddress("9 Test St", "Łódź", "PL", new GeoPoint(51.76, 19.46)),
        Office = office,
        Salary = new Money(1234.56m),
        Mood = Mood.Sad,
        ExternalRef = Guid.NewGuid(),
        IsVip = true,
        Email = new Email(name + "@example.com"),
    };

    private async Task<Dictionary<string, object?>> RawPersonAsync(PersonId id)
    {
        await using DbConnection connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM {Fixture.Q("People")} WHERE {Fixture.Q("Id")} = {id.Value}";
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        return Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetValue(i));
    }

    // ------------------------------------------------------------------ VAL-1 / VAL-2

    [Fact]
    [Trait("Requirement", "VAL-1")]
    public async Task Complex_types_including_a_nested_struct_are_materialized()
    {
        await using var db = Fixture.Values();

        var ann = await db.People.SingleAsync(p => p.Name == "Ann", Ct);

        Assert.Equal(new PostalAddress("1 Rynek", "Kraków", "PL", new GeoPoint(50.06, 19.94)), ann.HomeAddress);
        Assert.Equal(new OfficeDesk("HQ", 3), ann.Office);
    }

    [Fact]
    [Trait("Requirement", "VAL-1")]
    [Trait("Requirement", "VAL-2")]
    public async Task Complex_types_round_trip_through_insert_with_default_column_names()
    {
        await using var db = Fixture.Values();
        var person = NewPerson(Unique("cx"));

        await db.People.InsertAsync(person, Ct);

        var raw = await RawPersonAsync(person.Id);
        Assert.Equal("Łódź", raw["HomeAddress_City"]);
        Assert.Equal(51.76, Convert.ToDouble(raw["HomeAddress_Location_Lat"], CultureInfo.InvariantCulture), 6);
        Assert.Null(raw["Office_Building"]);
        Assert.Null(raw["Office_Floor"]);
        var loaded = await db.People.SingleAsync(p => p.Id == person.Id, Ct);
        Assert.Equal(person.HomeAddress, loaded.HomeAddress);
        Assert.Null(loaded.Office);
    }

    [Fact]
    [Trait("Requirement", "VAL-2")]
    public async Task Optional_complex_type_set_then_cleared_with_UpdateAsync()
    {
        await using var db = Fixture.Values();
        var person = NewPerson(Unique("opt"), new OfficeDesk("Annex", 0));
        await db.People.InsertAsync(person, Ct);
        Assert.Equal(new OfficeDesk("Annex", 0), (await db.People.SingleAsync(p => p.Id == person.Id, Ct)).Office);

        person.Office = null;
        person.HomeAddress = person.HomeAddress with { City = "Poznań", Location = new GeoPoint(52.4, 16.9) };
        await db.People.UpdateAsync(person, Ct);

        var loaded = await db.People.SingleAsync(p => p.Id == person.Id, Ct);
        Assert.Null(loaded.Office);
        Assert.Equal("Poznań", loaded.HomeAddress.City);
        Assert.Equal(new GeoPoint(52.4, 16.9), loaded.HomeAddress.Location);
        Assert.Null((await RawPersonAsync(person.Id))["Office_Floor"]);
    }

    [Fact]
    [Trait("Requirement", "VAL-1")]
    [Trait("Requirement", "VAL-2")]
    public async Task Complex_members_in_predicates_including_nested_and_optional()
    {
        await using var db = Fixture.Values();

        AssertSeq(["Ann"], Names(await Seeded(db).Where(p => p.HomeAddress.City == "Kraków").ToListAsync(Ct)));
        AssertSeq(["Ann", "Cid"], Names(await Seeded(db).Where(p => p.HomeAddress.Country == "PL").ToListAsync(Ct)));
        AssertSeq(["Ben"], Names(await Seeded(db).Where(p => p.HomeAddress.Location.Lat > 55).ToListAsync(Ct)));
        AssertSeq(["Ben"], Names(await Seeded(db).Where(p => p.Office == null).ToListAsync(Ct)));
        AssertSeq(["Ann", "Cid"], Names(await Seeded(db).Where(p => p.Office != null).ToListAsync(Ct)));
        AssertSeq(["Ann"], Names(await Seeded(db).Where(p => p.Office!.Floor == 3).ToListAsync(Ct)));
        AssertSeq(["Cid"], Names(await Seeded(db).Where(p => p.Office!.Building == "Dock").ToListAsync(Ct)));
    }

    [Fact]
    [Trait("Requirement", "VAL-1")]
    public async Task Complex_types_in_projections_and_ordering()
    {
        await using var db = Fixture.Values();

        var addresses = await Seeded(db).OrderBy(p => p.HomeAddress.Location.Lat).Select(p => p.HomeAddress).ToListAsync(Ct);
        var points = await Seeded(db).OrderBy(p => p.Name).Select(p => new { p.Name, p.HomeAddress.Location, p.Office }).ToListAsync(Ct);

        AssertSeq(["Kraków", "Gdańsk", "Oslo"], addresses.Select(a => a.City));
        Assert.Equal(new GeoPoint(59.91, 10.75), points[1].Location);
        Assert.Null(points[1].Office);
        Assert.Equal(new OfficeDesk("Dock", 0), points[2].Office);
    }

    [Fact]
    [Trait("Requirement", "VAL-1")]
    [Trait("Requirement", "WRT-5")]
    public async Task ExecuteUpdate_can_set_a_complex_type_member()
    {
        await using var db = Fixture.Values();
        var person = NewPerson(Unique("xu"));
        await db.People.InsertAsync(person, Ct);

        var updated = await db.People.Where(p => p.Id == person.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.HomeAddress.City, "Toruń"), Ct);

        Assert.Equal(1, updated);
        Assert.Equal("Toruń", (await RawPersonAsync(person.Id))["HomeAddress_City"]);
    }

    // ------------------------------------------------------------------ VAL-3 / VAL-4: storage format

    [Fact]
    [Trait("Requirement", "VAL-3")]
    [Trait("Requirement", "VAL-4")]
    public async Task Converted_values_are_stored_in_the_provider_format()
    {
        await using var db = Fixture.Values();
        var person = NewPerson(Unique("fmt"));
        person.LegacyKey = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");

        await db.People.InsertAsync(person, Ct);

        var raw = await RawPersonAsync(person.Id);
        Assert.Equal("Sad", raw["Mood"]);
        Assert.Equal(person.ExternalRef.ToString(), Convert.ToString(raw["ExternalRef"], CultureInfo.InvariantCulture), ignoreCase: true);
        Assert.Equal(1, Convert.ToInt32(raw["IsVip"], CultureInfo.InvariantCulture));
        Assert.Equal(1234.56m, Convert.ToDecimal(raw["Salary"], CultureInfo.InvariantCulture));
        Assert.Equal(person.Email.Value, raw["Email"]);
        Assert.Equal(person.LegacyKey.Value.ToByteArray(), Assert.IsType<byte[]>(raw["LegacyKey"]));
        Assert.True(person.Id.Value > 3);
    }

    [Fact]
    [Trait("Requirement", "VAL-3")]
    [Trait("Requirement", "VAL-4")]
    public async Task Converted_values_are_read_back()
    {
        await using var db = Fixture.Values();
        var original = NewPerson(Unique("read"));
        original.LegacyKey = Guid.NewGuid();
        await db.People.InsertAsync(original, Ct);

        var ann = await db.People.SingleAsync(p => p.Name == "Ann", Ct);
        var loaded = await db.People.SingleAsync(p => p.Id == original.Id, Ct);

        Assert.Equal((Mood.Happy, AnnRef, true, new Money(1000.00m), new Email("ann@example.com"), (Guid?)null), (ann.Mood, ann.ExternalRef, ann.IsVip, ann.Salary, ann.Email, ann.LegacyKey));
        Assert.Equal((original.Mood, original.ExternalRef, original.IsVip, original.Salary, original.Email, original.LegacyKey), (loaded.Mood, loaded.ExternalRef, loaded.IsVip, loaded.Salary, loaded.Email, loaded.LegacyKey));
    }

    // ------------------------------------------------------------------ VAL-5: converted values in queries

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public async Task Converted_values_in_comparisons_with_constants_and_parameters()
    {
        await using var db = Fixture.Values();
        var sad = Mood.Sad;
        var thousand = new Money(1000.00m);
        var bensEmail = new Email("ben@example.com");
        var annRef = AnnRef;

        AssertSeq(["Ann"], Names(await Seeded(db).Where(p => p.Mood == Mood.Happy).ToListAsync(Ct)));
        AssertSeq(["Ben"], Names(await Seeded(db).Where(p => p.Mood == sad).ToListAsync(Ct)));
        AssertSeq(["Ann", "Cid"], Names(await Seeded(db).Where(p => p.Salary == thousand).ToListAsync(Ct)));
        AssertSeq(["Ben"], Names(await Seeded(db).Where(p => p.Email == bensEmail).ToListAsync(Ct)));
        AssertSeq(["Ann"], Names(await Seeded(db).Where(p => p.ExternalRef == annRef).ToListAsync(Ct)));
        AssertSeq(["Ann"], Names(await Seeded(db).Where(p => p.IsVip).ToListAsync(Ct)));
        AssertSeq(["Ben", "Cid"], Names(await Seeded(db).Where(p => !p.IsVip).ToListAsync(Ct)));
        AssertSeq(["Ann", "Ben", "Cid"], Names(await Seeded(db).Where(p => p.LegacyKey == null).ToListAsync(Ct)));
    }

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public async Task Converted_values_in_Contains()
    {
        await using var db = Fixture.Values();
        List<Mood> moods = [Mood.Happy, Mood.Neutral];
        List<Guid> refs = [AnnRef, Guid.NewGuid()];
        List<Money> salaries = [new Money(2500.50m)];

        AssertSeq(["Ann", "Cid"], Names(await Seeded(db).Where(p => moods.Contains(p.Mood)).ToListAsync(Ct)));
        AssertSeq(["Ann"], Names(await Seeded(db).Where(p => refs.Contains(p.ExternalRef)).ToListAsync(Ct)));
        AssertSeq(["Ben"], Names(await Seeded(db).Where(p => salaries.Contains(p.Salary)).ToListAsync(Ct)));
    }

    [Fact]
    [Trait("Requirement", "VAL-5")]
    [Trait("Requirement", "QRY-6")]
    public async Task Strongly_typed_ids_as_keys_FindAsync_and_Contains()
    {
        await using var db = Fixture.Values();
        List<PersonId> ids = [new PersonId(1), new PersonId(3), new PersonId(int.MaxValue)];
        var ben = new PersonId(2);

        Assert.Equal("Ann", (await db.People.FindAsync([new PersonId(1)], Ct))?.Name);
        Assert.Equal("Ben", (await db.People.SingleAsync(p => p.Id == ben, Ct)).Name);
        AssertSeq(["Ann", "Cid"], Names(await db.People.Where(p => ids.Contains(p.Id)).ToListAsync(Ct)));
        Assert.Equal(new PersonId(3), (await db.People.SingleAsync(p => p.Name == "Cid", Ct)).Id);
    }

    [Fact]
    [Trait("Requirement", "VAL-5")]
    [Trait("Requirement", "MAP-1")]
    [Trait("Requirement", "REL-3")]
    public async Task Strongly_typed_foreign_keys_in_navigations_and_includes()
    {
        await using var db = Fixture.Values();
        var annId = new PersonId(1);

        var annPets = await db.Pets.Where(p => p.OwnerId == annId).ToListAsync(Ct);
        var cidsPet = await db.Pets.SingleAsync(p => p.Owner!.Name == "Cid", Ct);
        var ann = await db.People.Include(p => p.Pets).SingleAsync(p => p.Id == annId, Ct);

        AssertSeq(["Rex", "Tom"], annPets.Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Kit", cidsPet.Name);
        AssertSeq(["Rex", "Tom"], ann.Pets.Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.All(ann.Pets, p => Assert.Same(ann, p.Owner));
    }

    [Fact]
    [Trait("Requirement", "VAL-5")]
    public async Task Strongly_typed_key_is_read_back_on_insert_and_used_as_fk()
    {
        await using var db = Fixture.Values();
        var owner = NewPerson(Unique("owner"));
        await db.People.InsertAsync(owner, Ct);
        var pet = new Pet { OwnerId = owner.Id, Name = "Fido" };

        await db.Pets.InsertAsync(pet, Ct);

        Assert.True(owner.Id.Value > 3);
        Assert.Equal(owner.Id, (await db.Pets.SingleAsync(p => p.Id == pet.Id, Ct)).OwnerId);
        Assert.Equal(1, await db.People.Where(p => p.Id == owner.Id).Select(p => p.Pets.Count()).SingleAsync(Ct));
    }
}

[Collection(PostgreSqlSpecCollection.Name)]
public sealed class PostgreSqlValSpecTests(PostgreSqlSpecFixture fixture) : ValSpecTests(fixture);

[Collection(SqlServerSpecCollection.Name)]
public sealed class SqlServerValSpecTests(SqlServerSpecFixture fixture) : ValSpecTests(fixture);
