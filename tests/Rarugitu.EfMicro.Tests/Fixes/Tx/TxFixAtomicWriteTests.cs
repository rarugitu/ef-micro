using System.Reflection;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Tests.Fixes.Tx;

/// <summary>The shared AtomicWrite.None never changes: it would otherwise keep a failure (with key values) alive for good.</summary>
public class TxFixAtomicWriteTests
{
    [Fact]
    public async Task The_shared_None_instance_keeps_no_state()
    {
        var none = AtomicWrite.None;

        none.Fail(new InvalidOperationException("first failure"));
        await none.CommitAsync(TestContext.Current.CancellationToken);
        await none.DisposeAsync();

        Assert.Null(Field("_failure").GetValue(none));
        Assert.Equal(false, Field("_completed").GetValue(none));
        Assert.Equal("SELECT 1", none.Wrap("SELECT 1"));
    }

    private static FieldInfo Field(string name)
        => typeof(AtomicWrite).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
           ?? throw new InvalidOperationException($"AtomicWrite has no field {name}; update this test.");
}
