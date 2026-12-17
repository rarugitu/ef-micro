namespace Rarugitu.EfMicro.IntegrationTests.Infrastructure;

/// <summary>What a client-generated Guid key looks like per provider (MAP-10).</summary>
public static class GeneratedGuids
{
    /// <summary>
    /// PostgreSQL: a version 7 Guid. SQL Server: a SQL Server-ordered Guid, whose bytes SQL Server compares first
    /// (10 to 15, then 8 and 9) hold a tick count close to now.
    /// </summary>
    public static void AssertGenerated(bool sqlServer, Guid key)
    {
        Assert.NotEqual(Guid.Empty, key);
        if (!sqlServer)
        {
            Assert.Equal(7, key.Version);
            return;
        }

        var bytes = key.ToByteArray();
        long counter = 0;
        foreach (var i in (int[])[10, 11, 12, 13, 14, 15, 8, 9])
        {
            counter = (counter << 8) | bytes[i];
        }

        Assert.InRange(counter, DateTime.UtcNow.Ticks - TimeSpan.TicksPerDay, DateTime.UtcNow.Ticks + TimeSpan.TicksPerDay);
    }
}
