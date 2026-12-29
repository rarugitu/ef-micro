using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary>Numbers whose SQL type differs from the C# type: the results must be C#'s.</summary>
public abstract class NumberResultTests(TypesFixture fixture) : ProviderTestBase(fixture)
{
    [Fact]
    public async Task Ulong_division_truncates()
    {
        ulong two = 2, max = ulong.MaxValue;

        await SameAsync(r => r.U / 2);
        await SameAsync(r => r.U / two);
        await SameAsync(r => (r.U - 1) / max);
        await SameAsync(r => r.OptU / 2);
        await SameIdsAsync(r => r.U / 2 == 3);
        await SameIdsAsync(r => r.U / 2 * 2 == r.U);
        await SameIdsAsync(r => 100 / r.U > 12);
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlNumberResultTests(TypesPostgreSqlFixture fixture) : NumberResultTests(fixture);

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerNumberResultTests(TypesSqlServerFixture fixture) : NumberResultTests(fixture);
