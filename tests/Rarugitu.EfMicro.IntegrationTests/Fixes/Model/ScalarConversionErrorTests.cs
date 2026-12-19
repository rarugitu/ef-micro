namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>
/// M-12: a stored value that its converter cannot read (an unknown enum name or boolean text, an overflow) is an error
/// naming the column also in scalar and anonymous projections, not only when an entity is read; <c>~</c> on flags
/// stored as text is a translation error in a filter and runs on the client in the final projection.
/// </summary>
public abstract class ScalarConversionErrorTests(ModelFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> InsertRawAsync(string status = "Open", string flag = "true", string perms = "None", int active = 0)
    {
        var marker = "m" + Guid.NewGuid().ToString("N")[..12];
        await fixture.ExecuteAsync(
            $"INSERT INTO {fixture.Q("mf_flags")} ({fixture.Q("Marker")}, {fixture.Q("Flag")}, {fixture.Q("Status")}, {fixture.Q("Perms")}, {fixture.Q("Active")}) "
            + $"VALUES ('{marker}', '{flag}', '{status}', '{perms}', {active})",
            Ct);
        return marker;
    }

    [Fact]
    public async Task An_unknown_enum_name_in_a_scalar_projection_names_the_column()
    {
        var marker = await InsertRawAsync(status: "Bogus");
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Where(r => r.Marker == marker).Select(r => r.Status).ToListAsync(Ct));

        Assert.StartsWith("EF Micro: the value of the column 'Status' could not be read as 'MfFlagStatus' from the store type '", error.Message, StringComparison.Ordinal);
        Assert.Contains("' through its value converter (ArgumentException). See the inner exception.", error.Message, StringComparison.Ordinal);
        Assert.IsType<ArgumentException>(error.InnerException);

        error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Where(r => r.Marker == marker).Select(r => r.Status).FirstAsync(Ct));
        Assert.Contains("the value of the column 'Status' could not be read as 'MfFlagStatus'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_enum_name_in_an_anonymous_projection_names_the_column_and_the_member()
    {
        var marker = await InsertRawAsync(status: "Bogus");
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        var same = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.Rows.Where(r => r.Marker == marker).Select(r => new { r.Marker, r.Status }).ToListAsync(Ct));
        var renamed = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.Rows.Where(r => r.Marker == marker).Select(r => new { r.Marker, State = (MfFlagStatus?)r.Status }).ToListAsync(Ct));

        Assert.Contains("the value of the column 'Status' could not be read as 'MfFlagStatus'", same.Message, StringComparison.Ordinal);
        Assert.Contains("the value of the column 'Status' (projected as 'State') could not be read as 'MfFlagStatus'", renamed.Message, StringComparison.Ordinal);
        Assert.IsType<ArgumentException>(renamed.InnerException);
    }

    [Fact]
    public async Task Unknown_boolean_text_in_a_scalar_projection_names_the_column()
    {
        var marker = await InsertRawAsync(flag: "yes");
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Where(r => r.Marker == marker).Select(r => new { r.Id, r.Flag }).ToListAsync(Ct));

        Assert.Contains("the value of the column 'Flag' could not be read as 'Boolean'", error.Message, StringComparison.Ordinal);
        Assert.IsType<FormatException>(error.InnerException);
    }

    [Fact]
    public async Task An_overflow_in_a_converter_names_the_column()
    {
        var overflow = await InsertRawAsync(active: 100_000);
        var fits = await InsertRawAsync(active: 7);
        await using var db = new MfNarrowDb(fixture.Options<MfNarrowDb>());

        var marker = overflow;
        var scalar = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Where(r => r.Marker == marker).Select(r => r.Active).ToListAsync(Ct));
        var entity = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Where(r => r.Marker == marker).ToListAsync(Ct));

        Assert.Contains("the value of the column 'Active' could not be read as 'Int16'", scalar.Message, StringComparison.Ordinal);
        Assert.IsType<OverflowException>(scalar.InnerException);
        Assert.Contains("the value of the column 'Active' could not be read into the property 'MfNarrowRow.Active' of type 'Int16'", entity.Message, StringComparison.Ordinal);

        marker = fits;
        Assert.Equal(new short[] { 7 }, await db.Rows.Where(r => r.Marker == marker).Select(r => r.Active).ToListAsync(Ct));
    }

    [Fact]
    public async Task Bitwise_complement_of_flags_stored_as_text_is_a_translation_error_in_a_filter()
    {
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Where(r => (~r.Perms & MfPerms.Write) == 0).ToListAsync(Ct));

        Assert.Contains("the bitwise complement operator (~) cannot be applied to a value stored through a value converter in a non-integer column", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bitwise_complement_of_flags_stored_as_text_runs_on_the_client_where_that_is_allowed()
    {
        var marker = await InsertRawAsync(perms: "Read");
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        var query = db.Rows.Where(r => r.Marker == marker).Select(r => ~r.Perms);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => query.SingleAsync(Ct));
        var result = await query.AllowClientEvaluation().SingleAsync(Ct);

        Assert.Contains("the bitwise complement operator (~)", error.Message, StringComparison.Ordinal);
        Assert.Equal(~MfPerms.Read, result);
    }
}

[Collection(PostgreSqlModelCollection.Name)]
public sealed class PostgreSqlScalarConversionErrorTests(PostgreSqlModelFixture fixture) : ScalarConversionErrorTests(fixture);

[Collection(SqlServerModelCollection.Name)]
public sealed class SqlServerScalarConversionErrorTests(SqlServerModelFixture fixture) : ScalarConversionErrorTests(fixture);

/// <summary>Maps mf_flags' int column Active to a short through a checked conversion.</summary>
public class MfNarrowRow
{
    public int Id { get; set; }

    public required string Marker { get; set; }

    public short Active { get; set; }
}

public sealed class MfNarrowDb(MicroContextOptions<MfNarrowDb> options) : MicroContext(options)
{
    public MicroSet<MfNarrowRow> Rows { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MfNarrowRow>(row =>
        {
            row.ToTable("mf_flags");
            row.Property(r => r.Active).HasConversion(v => (int)v, v => checked((short)v));
        });
}
