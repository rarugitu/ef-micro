namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>
/// M-12: NULL in a non-nullable string, enum names read ignoring case, conversion errors naming the column, bitwise
/// operators on flags stored as text, conditions set into converted booleans, and the materializer not re-running user
/// code after an exception.
/// </summary>
public abstract class SmallModelIssueRoundTripTests(ModelFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> InsertRawAsync(string status, string? note = null, string perms = "None", int active = 0)
    {
        var marker = "m" + Guid.NewGuid().ToString("N")[..12];
        await fixture.ExecuteAsync(
            $"INSERT INTO {fixture.Q("mf_flags")} ({fixture.Q("Marker")}, {fixture.Q("Flag")}, {fixture.Q("Status")}, {fixture.Q("Note")}, {fixture.Q("Perms")}, {fixture.Q("Active")}) "
            + $"VALUES ('{marker}', 'true', '{status}', {(note is null ? "NULL" : $"'{note}'")}, '{perms}', {active})",
            Ct);
        return marker;
    }

    [Fact]
    public async Task A_null_in_a_non_nullable_string_column_is_an_error_naming_the_property()
    {
        var withNull = await InsertRawAsync("Open");
        var withText = await InsertRawAsync("Open", note: "text");
        await using var db = new MfStrictNoteDb(fixture.Options<MfStrictNoteDb>());

        var marker = withNull;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Where(r => r.Marker == marker).ToListAsync(Ct));
        Assert.Contains("the column 'Note' returned NULL for the non-nullable property 'MfStrictNoteRow.Note' of type 'String'", error.Message);

        marker = withText;
        Assert.Equal("text", (await db.Rows.SingleAsync(r => r.Marker == marker, Ct)).Note);
    }

    [Fact]
    public async Task Enum_names_are_read_ignoring_case()
    {
        var marker = await InsertRawAsync("closed");
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        Assert.Equal(MfFlagStatus.Closed, (await db.Rows.SingleAsync(r => r.Marker == marker, Ct)).Status);
    }

    [Fact]
    public async Task An_unknown_enum_name_is_an_error_naming_the_column_and_property()
    {
        var marker = await InsertRawAsync("Bogus");
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Where(r => r.Marker == marker).ToListAsync(Ct));
        Assert.Contains("the value of the column 'Status' could not be read into the property 'MfFlagRow.Status' of type 'MfFlagStatus' through its value converter", error.Message);
        Assert.IsType<ArgumentException>(error.InnerException);
    }

    [Fact]
    public async Task A_bitwise_operator_on_flags_stored_as_text_is_a_translation_error()
    {
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Where(r => (r.Perms & MfPerms.Write) != 0).ToListAsync(Ct));

        Assert.Contains("a bitwise operator cannot be applied to a value stored through a value converter in a non-integer column", error.Message);
    }

    [Fact]
    public async Task A_condition_is_set_into_a_boolean_stored_as_a_number()
    {
        var on = await InsertRawAsync("Open", active: 1);
        var off = await InsertRawAsync("Open", active: 0);
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        var updated = await db.Rows.Where(r => r.Marker == on || r.Marker == off).ExecuteUpdateAsync(s => s.SetProperty(r => r.Active, r => !r.Active), Ct);

        Assert.Equal(2, updated);
        Assert.False((await db.Rows.SingleAsync(r => r.Marker == on, Ct)).Active);
        Assert.True((await db.Rows.SingleAsync(r => r.Marker == off, Ct)).Active);
        Assert.Equal(1, Convert.ToInt32(await fixture.ScalarAsync($"SELECT {fixture.Q("Active")} FROM {fixture.Q("mf_flags")} WHERE {fixture.Q("Marker")} = '{off}'", Ct)));

        await db.Rows.Where(r => r.Marker == on).ExecuteUpdateAsync(s => s.SetProperty(r => r.Active, r => r.Marker.StartsWith("m")), Ct);
        Assert.True((await db.Rows.SingleAsync(r => r.Marker == on, Ct)).Active);
    }

    [Fact]
    public async Task An_exception_from_a_setter_does_not_construct_the_entity_twice()
    {
        var id = Convert.ToInt32(await fixture.ScalarAsync(
            fixture.IsSqlServer
                ? "INSERT INTO [mf_people] ([First], [Last]) OUTPUT INSERTED.[Id] VALUES ('boom', 'x')"
                : "INSERT INTO \"mf_people\" (\"First\", \"Last\") VALUES ('boom', 'x') RETURNING \"Id\"",
            Ct));
        await using var db = new MfFragilePeopleDb(fixture.Options<MfFragilePeopleDb>());
        var before = MfFragilePerson.Constructed;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.People.Where(p => p.Id == id).ToListAsync(Ct));

        Assert.Equal("MfFragilePerson: boom", error.Message);
        Assert.Equal(1, MfFragilePerson.Constructed - before);
    }
}

[Collection(PostgreSqlModelCollection.Name)]
public sealed class PostgreSqlSmallModelIssueRoundTripTests(PostgreSqlModelFixture fixture) : SmallModelIssueRoundTripTests(fixture);

[Collection(SqlServerModelCollection.Name)]
public sealed class SqlServerSmallModelIssueRoundTripTests(SqlServerModelFixture fixture) : SmallModelIssueRoundTripTests(fixture);

[Flags]
public enum MfPerms
{
    None = 0,
    Read = 1,
    Write = 2,
}

/// <summary>Maps mf_flags with its nullable Note column declared as a non-nullable string.</summary>
public class MfStrictNoteRow
{
    public int Id { get; set; }

    public required string Marker { get; set; }

    public string Note { get; set; } = "";
}

public sealed class MfStrictNoteDb(MicroContextOptions<MfStrictNoteDb> options) : MicroContext(options)
{
    public MicroSet<MfStrictNoteRow> Rows { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MfStrictNoteRow>().ToTable("mf_flags");
}

/// <summary>A setter that throws for one value, and a constructor that counts its calls.</summary>
public class MfFragilePerson
{
    private static int _constructed;
    private string _first = "";

    public MfFragilePerson()
    {
        Interlocked.Increment(ref _constructed);
    }

    public static int Constructed => Volatile.Read(ref _constructed);

    public int Id { get; set; }

    public string First
    {
        get => _first;
        set => _first = value == "boom" ? throw new InvalidOperationException("MfFragilePerson: boom") : value;
    }

    public string Last { get; set; } = "";
}

public sealed class MfFragilePeopleDb(MicroContextOptions<MfFragilePeopleDb> options) : MicroContext(options)
{
    public MicroSet<MfFragilePerson> People { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MfFragilePerson>().ToTable("mf_people");
}
