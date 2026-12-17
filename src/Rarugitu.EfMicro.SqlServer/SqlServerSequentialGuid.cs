namespace Rarugitu.EfMicro.SqlServer;

/// <summary>
/// Guids that sort in generation order the way SQL Server compares <c>uniqueidentifier</c> (MAP-10), as EF Core's SQL
/// Server provider generates them: SQL Server compares bytes 10 to 15 first, then 8 and 9, then 6 and 7, 4 and 5, and 0
/// to 3 last (in the order of <see cref="Guid.ToByteArray()"/>, which is how SqlClient sends a Guid). A counter that
/// starts at the current time in ticks and is incremented atomically for every Guid is written big-endian into bytes
/// 10 to 15 and 8 to 9; the other eight bytes are random. So the Guids of one process sort in the order they were
/// generated, on any thread, and a restarted process continues after them unless it ran ahead of the clock by more
/// than the restart took (one tick, 100 ns, per Guid).
/// </summary>
internal static class SqlServerSequentialGuid
{
    private static long s_counter = DateTime.UtcNow.Ticks;

    public static Guid Next()
    {
        Span<byte> bytes = stackalloc byte[16];
        Guid.NewGuid().TryWriteBytes(bytes);
        var counter = Interlocked.Increment(ref s_counter);
        bytes[10] = (byte)(counter >> 56);
        bytes[11] = (byte)(counter >> 48);
        bytes[12] = (byte)(counter >> 40);
        bytes[13] = (byte)(counter >> 32);
        bytes[14] = (byte)(counter >> 24);
        bytes[15] = (byte)(counter >> 16);
        bytes[8] = (byte)(counter >> 8);
        bytes[9] = (byte)counter;
        return new Guid(bytes);
    }
}
