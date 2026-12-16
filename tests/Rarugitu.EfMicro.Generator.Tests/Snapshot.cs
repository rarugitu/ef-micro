using System.Runtime.CompilerServices;

namespace Rarugitu.EfMicro.Generator.Tests;

/// <summary>
/// Minimal snapshot assertions: compares text with <c>Snapshots/&lt;name&gt;.verified.txt</c>. On a mismatch it writes
/// <c>.received.txt</c> next to it and fails; set <c>EFMICRO_ACCEPT_SNAPSHOTS=1</c> to accept the new output.
/// </summary>
internal static class Snapshot
{
    public static void Match(string name, string actual, [CallerFilePath] string callerFile = "")
    {
        var directory = Path.Combine(Path.GetDirectoryName(callerFile)!, "Snapshots");
        Directory.CreateDirectory(directory);
        var verified = Path.Combine(directory, name + ".verified.txt");
        var received = Path.Combine(directory, name + ".received.txt");
        actual = actual.Replace("\r\n", "\n", StringComparison.Ordinal);

        if (Environment.GetEnvironmentVariable("EFMICRO_ACCEPT_SNAPSHOTS") == "1")
        {
            File.WriteAllText(verified, actual);
            File.Delete(received);
            return;
        }

        var expected = File.Exists(verified) ? File.ReadAllText(verified).Replace("\r\n", "\n", StringComparison.Ordinal) : null;
        if (expected == actual)
        {
            File.Delete(received);
            return;
        }

        File.WriteAllText(received, actual);
        Assert.Fail(expected is null
            ? $"No snapshot '{name}' yet. Review {received} and rerun with EFMICRO_ACCEPT_SNAPSHOTS=1 to accept it."
            : $"The output differs from snapshot '{name}'. Compare {received} with {verified}; rerun with EFMICRO_ACCEPT_SNAPSHOTS=1 to accept it.");
    }
}
