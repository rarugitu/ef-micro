namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>
/// M-8: bool stored as text through HasConversion&lt;string&gt;() writes "true"/"false", reads them case-insensitively and
/// rejects anything else with an error that names the column and the property (no silent false).
/// </summary>
public abstract class StringConversionReadTests(ModelFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> InsertRawAsync(string flag, string status)
    {
        var marker = "m" + Guid.NewGuid().ToString("N")[..12];
        await fixture.ExecuteAsync(
            $"INSERT INTO {fixture.Q("mf_flags")} ({fixture.Q("Marker")}, {fixture.Q("Flag")}, {fixture.Q("Status")}) VALUES ('{marker}', '{flag}', '{status}')",
            Ct);
        return marker;
    }

    [Fact]
    public async Task Bool_is_written_as_true_or_false_text()
    {
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());
        var marker = "m" + Guid.NewGuid().ToString("N")[..12];

        await db.Rows.InsertAsync(new MfFlagRow { Marker = marker, Flag = true, Status = MfFlagStatus.Open }, Ct);

        Assert.Equal("true", await fixture.ScalarAsync($"SELECT {fixture.Q("Flag")} FROM {fixture.Q("mf_flags")} WHERE {fixture.Q("Marker")} = '{marker}'", Ct));
        Assert.True((await db.Rows.SingleAsync(r => r.Marker == marker, Ct)).Flag);
    }

    [Theory]
    [InlineData("TRUE", true)]
    [InlineData("False", false)]
    public async Task Bool_text_is_read_case_insensitively(string stored, bool expected)
    {
        var marker = await InsertRawAsync(stored, "Open");
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        Assert.Equal(expected, (await db.Rows.SingleAsync(r => r.Marker == marker, Ct)).Flag);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("yes")]
    [InlineData("Y")]
    public async Task Unknown_bool_text_is_an_error_naming_the_property(string stored)
    {
        var marker = await InsertRawAsync(stored, "Open");
        await using var db = new MfFlagsDb(fixture.Options<MfFlagsDb>());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Rows.Where(r => r.Marker == marker).ToListAsync(Ct));
        Assert.Contains("column 'Flag'", error.Message);
        Assert.Contains("'MfFlagRow.Flag'", error.Message);
        Assert.IsType<FormatException>(error.InnerException);
    }
}

[Collection(PostgreSqlModelCollection.Name)]
public sealed class PostgreSqlStringConversionReadTests(PostgreSqlModelFixture fixture) : StringConversionReadTests(fixture);

[Collection(SqlServerModelCollection.Name)]
public sealed class SqlServerStringConversionReadTests(SqlServerModelFixture fixture) : StringConversionReadTests(fixture);

public enum MfFlagStatus
{
    Open,
    Closed,
}

public class MfFlagRow
{
    public int Id { get; set; }

    public required string Marker { get; set; }

    public bool Flag { get; set; }

    public MfFlagStatus Status { get; set; }

    public bool Active { get; set; }

    public MfPerms Perms { get; set; }

    public string? Note { get; set; }
}

public sealed class MfFlagsDb(MicroContextOptions<MfFlagsDb> options) : MicroContext(options)
{
    public MicroSet<MfFlagRow> Rows { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MfFlagRow>(row =>
        {
            row.ToTable("mf_flags");
            row.Property(r => r.Flag).HasConversion<string>();
            row.Property(r => r.Status).HasConversion<string>();
            row.Property(r => r.Active).HasConversion<int>();
            row.Property(r => r.Perms).HasConversion<string>();
        });
}
