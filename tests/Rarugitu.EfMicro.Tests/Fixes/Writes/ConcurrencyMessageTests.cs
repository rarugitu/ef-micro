namespace Rarugitu.EfMicro.Tests.Fixes.Writes;

public class WritesUnitPerson
{
    [System.ComponentModel.DataAnnotations.Key]
    public string Email { get; set; } = "";

    public string Name { get; set; } = "";
}

public sealed class WritesUnitPersonContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<WritesUnitPerson> People { get; set; } = null!;

    public static WritesUnitPersonContext Create(WritesFakeConnection connection, bool sqlServer, bool sensitive)
    {
        var builder = new MicroContextOptionsBuilder();
        if (sqlServer)
        {
            builder.UseSqlServer(connection);
        }
        else
        {
            builder.UseNpgsql(connection);
        }

        if (sensitive)
        {
            builder.EnableSensitiveDataLogging();
        }

        return new(builder.Options);
    }
}

/// <summary>W-12: concurrency messages contain key values only with sensitive data logging.</summary>
public sealed class ConcurrencyMessageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Secret = "secret.person@example.com";

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Key_values_are_in_the_message_only_with_sensitive_data_logging(bool sqlServer, bool sensitive)
    {
        var connection = new WritesFakeConnection { NonQuery = _ => 0, Scalar = _ => 0 };
        await using var db = WritesUnitPersonContext.Create(connection, sqlServer, sensitive);
        var person = new WritesUnitPerson { Email = Secret, Name = "x" };

        var update = await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.People.UpdateAsync(person, Ct));
        var delete = await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.People.DeleteAsync(person, Ct));

        foreach (var error in new[] { update, delete })
        {
            Assert.Equal([Secret], error.KeyValues);
            Assert.Equal(typeof(WritesUnitPerson), error.EntityType);
            Assert.Contains("'WritesUnitPerson'", error.Message, StringComparison.Ordinal);
            Assert.Contains("affected 0 rows", error.Message, StringComparison.Ordinal);
            if (sensitive)
            {
                Assert.Contains($"with key (Email = '{Secret}')", error.Message, StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain(Secret, error.Message, StringComparison.Ordinal);
            }
        }
    }
}
