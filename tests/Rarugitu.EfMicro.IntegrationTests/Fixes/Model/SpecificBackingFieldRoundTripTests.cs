namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Model;

/// <summary>Read-only properties over backing fields of a more specific type (<c>int</c> for <c>int?</c>, a list for its interface) are stored and read with generated code too.</summary>
public abstract class SpecificBackingFieldRoundTripTests(ModelFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_values_are_written_and_read_back()
    {
        await using var db = new MfPlayersDb(fixture.Options<MfPlayersDb>());
        var name = "p" + Guid.NewGuid().ToString("N")[..10];
        var player = new MfPlayer { Name = name };
        player.Win(42, "a", "b");

        await db.Players.InsertAsync(player, Ct);

        var read = await db.Players.SingleAsync(p => p.Name == name && p.Score == 42, Ct);
        Assert.Equal(42, read.Score);
        Assert.Equal(["a", "b"], read.Tags);
    }
}

[Collection(PostgreSqlModelCollection.Name)]
public sealed class PostgreSqlSpecificBackingFieldRoundTripTests(PostgreSqlModelFixture fixture) : SpecificBackingFieldRoundTripTests(fixture);

[Collection(SqlServerModelCollection.Name)]
public sealed class SqlServerSpecificBackingFieldRoundTripTests(SqlServerModelFixture fixture) : SpecificBackingFieldRoundTripTests(fixture);

public class MfPlayer
{
    private int _score;
    private List<string> _tags = [];

    public int Id { get; set; }

    public required string Name { get; set; }

    public int? Score => _score;

    public IReadOnlyList<string> Tags => _tags;

    public void Win(int score, params string[] tags) => (_score, _tags) = (score, [.. tags]);
}

public sealed class MfPlayersDb(MicroContextOptions<MfPlayersDb> options) : MicroContext(options)
{
    public MicroSet<MfPlayer> Players { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MfPlayer>().ToTable("mf_players");
        modelBuilder.Entity<MfPlayer>().Property(p => p.Tags).HasConversion(t => string.Join(',', t), t => t.Split(',', StringSplitOptions.None).ToList());
    }
}
