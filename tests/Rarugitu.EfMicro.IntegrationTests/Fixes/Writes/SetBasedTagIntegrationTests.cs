using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>W-9: TagWith comments reach the database on ExecuteUpdate/ExecuteDelete (QRY-12).</summary>
public abstract class SetBasedTagIntegrationTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    [Fact]
    public async Task Tagged_set_based_writes_run_and_log_their_tags()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        var name = Unique("tag");
        await Fixture.InsertRawAsync("WfxSlow", new Dictionary<string, string> { ["Name"] = WritesFixFixture.Lit(name) }, Ct);
        await using var db = Fixture.Context(o => o.UseLoggerFactory(factory));

        Assert.Equal(1, await db.WfxSlow.TagWith("rename slow rows").Where(s => s.Name == name).ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, name + "-x"), Ct));
        Assert.Equal(1, await db.WfxSlow.TagWith("purge slow rows").OrderBy(s => s.Id).Where(s => s.Name == name + "-x").Take(5).ExecuteDeleteAsync(Ct));

        var commands = logs.Messages.Where(m => m.EventId.Id == 20101).Select(m => m.Message).ToArray();
        Assert.Contains(commands, m => m.Contains("-- rename slow rows\n", StringComparison.Ordinal) && m.Contains("UPDATE", StringComparison.Ordinal));
        Assert.Contains(commands, m => m.Contains("-- purge slow rows\n", StringComparison.Ordinal) && m.Contains("DELETE", StringComparison.Ordinal));
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlSetBasedTagIntegrationTests(PostgreSqlWritesFixFixture fixture) : SetBasedTagIntegrationTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerSetBasedTagIntegrationTests(SqlServerWritesFixFixture fixture) : SetBasedTagIntegrationTests(fixture);
