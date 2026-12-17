using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

[Keyless]
public class WritesUnitKeyless
{
    public int Value { get; set; }

    public string Name { get; set; } = "";
}

public sealed class WritesUnitKeylessContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<WritesUnitKeyless> Rows { get; set; } = null!;

    public static WritesUnitKeylessContext Create(WritesFakeConnection connection)
        => new(new MicroContextOptionsBuilder().UseNpgsql(connection).Options);
}

/// <summary>W-10: ExecuteDelete/ExecuteUpdate on keyless entity types throw, as PRD MAP-8 says ("writes throw").</summary>
public sealed class KeylessSetBasedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_and_ExecuteUpdate_on_a_keyless_type_throw_without_touching_the_database(bool update)
    {
        var connection = new WritesFakeConnection();
        await using var db = WritesUnitKeylessContext.Create(connection);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => update
            ? db.Rows.Where(r => r.Value > 1).ExecuteUpdateAsync(s => s.SetProperty(r => r.Name, "x"), Ct)
            : db.Rows.Where(r => r.Value > 1).ExecuteDeleteAsync(Ct));

        Assert.Contains("'WritesUnitKeyless' is keyless", error.Message, StringComparison.Ordinal);
        Assert.Contains(update ? "cannot be updated with ExecuteUpdate" : "cannot be deleted with ExecuteDelete", error.Message, StringComparison.Ordinal);
        Assert.Contains("read-only (MAP-8)", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SetProperty must select", error.Message, StringComparison.Ordinal);
        Assert.Empty(connection.Executed);
    }

    [Fact]
    public void Keyless_write_SQL_cannot_be_rendered_either()
    {
        using var db = WritesUnitKeylessContext.Create(new WritesFakeConnection());

        Assert.Throws<InvalidOperationException>(() => db.Rows.DeleteSql());
        Assert.Throws<InvalidOperationException>(() => db.Rows.UpdateSql(s => s.SetProperty(r => r.Value, 1)));
    }
}
