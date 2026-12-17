using System.Globalization;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>W-12: MicroConcurrencyException messages name key values only with sensitive data logging.</summary>
public abstract class ConcurrencyMessageIntegrationTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_row_message_names_the_key_only_with_sensitive_data_logging(bool sensitive)
    {
        const int missingId = int.MaxValue - 11;
        await using var db = Fixture.Context(o => o.EnableSensitiveDataLogging(sensitive));

        var error = await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxVersioned.UpdateAsync(new WfxVersioned { Id = missingId, Name = "x" }, Ct));

        Assert.Equal([(object?)missingId], error.KeyValues);
        Assert.Equal(sensitive, error.Message.Contains(missingId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlConcurrencyMessageIntegrationTests(PostgreSqlWritesFixFixture fixture) : ConcurrencyMessageIntegrationTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerConcurrencyMessageIntegrationTests(SqlServerWritesFixFixture fixture) : ConcurrencyMessageIntegrationTests(fixture);
