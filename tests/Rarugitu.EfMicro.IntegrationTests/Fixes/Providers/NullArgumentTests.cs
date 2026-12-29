using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>NULL constants and arguments where C# has a plain result.</summary>
public abstract class NullArgumentTests(TypesFixture fixture) : ProviderTestBase(fixture)
{
    [Fact]
    public async Task Replacing_with_null_removes_the_text()
    {
        string? none = null;

        await SameAsync(r => r.Code.Replace("b", null));
        await SameAsync(r => r.Code.Replace("b", none));
        await SameAsync(r => r.Num.Replace("1", r.Note));
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlNullArgumentTests(TypesPostgreSqlFixture fixture) : NullArgumentTests(fixture);

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerNullArgumentTests(TypesSqlServerFixture fixture) : NullArgumentTests(fixture);
