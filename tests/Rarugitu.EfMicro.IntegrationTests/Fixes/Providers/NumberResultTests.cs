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

    [Fact]
    public async Task Float_constants_compare_as_floats()
    {
        await SameIdsAsync(r => r.F == 0.1f);
        await SameIdsAsync(r => r.F > 0.1f);
        await SameIdsAsync(r => r.F <= 0.1f);
        await SameIdsAsync(r => r.F == 3.4e10f);
        await SameIdsAsync(r => r.F == 1e-30f);
        await SameIdsAsync(r => r.OptF == -2.5f);
        await SameIdsAsync(r => new[] { 0.1f, 3.4e10f }.Contains(r.F));
        await SameIdsAsync(r => (r.OptF ?? 0.1f) == 0.1f);
    }

    [Fact]
    public async Task Float_constants_compute_floats()
    {
        await SameAsync(r => r.F * 2f);
        await SameAsync(r => r.Id == 1 ? 0.1f : r.F);
        await SameAsync(r => 0.1f);
    }

    [Fact]
    public async Task Convert_ToDecimal_keeps_the_digits()
    {
        await using var db = Db();

        await SameAsync(r => Convert.ToDecimal(r.D4));
        await SameIdsAsync(r => Convert.ToDecimal(r.D4) == 1.2345m);
        Assert.Equal([1.2345m, 99.123456m, -0.0001m], await db.PvRows.OrderBy(r => r.Id).Select(r => Convert.ToDecimal(r.Num)).ToListAsync(Ct));
    }

    [Fact]
    public async Task Functions_return_the_type_of_the_CSharp_method()
    {
        await SameAsync(r => new { A = MathF.Abs(r.F), B = Math.Abs(r.F), C = Math.Abs(r.Sh) });
        await SameAsync(r => new { A = MathF.Floor(r.F), B = MathF.Ceiling(r.F), C = MathF.Round(r.F), D = MathF.Truncate(r.F) });
        await SameAsync(r => new { A = MathF.Sqrt(r.F), B = MathF.Pow(r.Sh, 2f), C = MathF.Max(r.F, 1f), D = MathF.Sign(r.F) });
        await SameIdsAsync(r => MathF.Abs(r.F) == 0.1f);
        await SameIdsAsync(r => Math.Abs(r.Sh) == 3);
    }

    [Fact]
    public async Task Rounding_up_does_not_overflow()
    {
        await SameAsync(r => new { A = Math.Round(r.D5), B = Math.Round(r.D5, 1), C = Math.Ceiling(r.D5), D = Math.Floor(r.D5), E = Convert.ToInt32(r.D5) });
        await SameAsync(r => decimal.Round(r.D4, 2));
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlNumberResultTests(TypesPostgreSqlFixture fixture) : NumberResultTests(fixture);

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerNumberResultTests(TypesSqlServerFixture fixture) : NumberResultTests(fixture);
