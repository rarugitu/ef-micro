using Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Providers;

/// <summary><c>Convert</c> to and from <c>bool</c>.</summary>
public abstract class ConvertBooleanTests(TypesFixture fixture) : ProviderTestBase(fixture)
{
    [Fact]
    public async Task Booleans_convert_to_the_text_of_ToString()
    {
        await SameAsync(r => new { A = Convert.ToString(r.A), B = Convert.ToString(r.Id > 1), C = r.A.ToString() });
        await SameIdsAsync(r => Convert.ToString(r.A) == "True");
    }

    [Fact]
    public async Task Booleans_convert_to_numbers()
    {
        await SameAsync(r => new { A = Convert.ToInt16(r.A), B = Convert.ToInt32(r.A), C = Convert.ToInt64(r.A), D = Convert.ToDecimal(r.A), E = Convert.ToDouble(r.A) });
        await SameIdsAsync(r => Convert.ToInt64(r.A) == 1);
    }

    [Fact]
    public async Task Nulls_convert_as_in_DotNet()
    {
        // A comparison with null is false, and Convert.ToString(object) of null is "".
        await SameAsync(r => new { A = Convert.ToInt32(r.N > 2), B = Convert.ToInt64(r.N > 2), C = Convert.ToString(r.N > 2) });
        await SameIdsAsync(r => Convert.ToInt32(r.N > 2) == 0);
        await SameAsync(r => new { A = Convert.ToString(r.C), B = Convert.ToString(r.N) });
        await SameIdsAsync(r => Convert.ToString(r.C) == "True" || Convert.ToString(r.N) == "");
    }

    [Fact]
    public async Task Numbers_convert_to_booleans()
    {
        await SameAsync(r => new { A = Convert.ToBoolean(r.Sh), B = Convert.ToBoolean(r.Id - 1), C = Convert.ToBoolean(r.L), D = Convert.ToBoolean(r.Dbl), E = Convert.ToBoolean(r.D4), F = Convert.ToBoolean(r.F) });
        await SameIdsAsync(r => Convert.ToBoolean(r.L));
        await SameIdsAsync(r => !Convert.ToBoolean(r.L));
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlConvertBooleanTests(TypesPostgreSqlFixture fixture) : ConvertBooleanTests(fixture);

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerConvertBooleanTests(TypesSqlServerFixture fixture) : ConvertBooleanTests(fixture);
