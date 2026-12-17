namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

/// <summary>
/// S-3 (decimal defaults): on SQL Server a decimal without configured precision is decimal(18,2), and parameters were
/// sent with that scale, so SqlClient truncated 1.234 to 1.23 (wrong matches), 0.12345 to 0.12 in arithmetic, and
/// <c>(decimal)x</c> was cast to decimal(18,2). Results must follow C# (LINQ to Objects over the same rows).
/// </summary>
public abstract class DecimalDefaultsTests(TypesFixture fixture)
{
    private static readonly TypesDecimal[] Seed =
    [
        new() { Id = 1, Plain = 1.23m, Qty = 10, Ratio = 0.125 },
        new() { Id = 2, Plain = 2.50m, Qty = 3, Ratio = 2.5 },
        new() { Id = 3, Plain = 0.00m, Qty = 7, Ratio = 1024.0625 },
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TypesDecimalDb Db() => new(fixture.Options<TypesDecimalDb>());

    [Fact]
    public async Task Comparison_with_more_digits_than_the_column_does_not_match_a_rounded_row()
    {
        await using var db = Db();
        var value = 1.234m;

        var ids = await db.TypesDecimals.Where(d => d.Plain == value).Select(d => d.Id).ToListAsync(Ct);

        Assert.Equal(Seed.Where(d => d.Plain == value).Select(d => d.Id), ids);
    }

    [Fact]
    public async Task Arithmetic_with_a_parameter_keeps_its_scale()
    {
        await using var db = Db();
        var rate = 0.12345m;
        var limit = 1.2m;

        var ids = await db.TypesDecimals.Where(d => d.Qty * rate > limit).OrderBy(d => d.Id).Select(d => d.Id).ToListAsync(Ct);
        var products = await db.TypesDecimals.OrderBy(d => d.Id).Select(d => d.Qty * rate).ToListAsync(Ct);

        Assert.Equal(Seed.Where(d => d.Qty * rate > limit).Select(d => d.Id), ids);
        Assert.Equal(Seed.Select(d => d.Qty * rate), products);
    }

    [Fact]
    public async Task Decimal_cast_of_a_double_keeps_its_digits()
    {
        await using var db = Db();

        var values = await db.TypesDecimals.OrderBy(d => d.Id).Select(d => (decimal)d.Ratio).ToListAsync(Ct);
        var integers = await db.TypesDecimals.OrderBy(d => d.Id).Select(d => (decimal)d.Qty / 8).ToListAsync(Ct);

        Assert.Equal(Seed.Select(d => (decimal)d.Ratio), values);
        Assert.Equal(Seed.Select(d => (decimal)d.Qty / 8), integers);
    }

    [Fact]
    public async Task Writes_round_extra_digits_to_the_column_scale()
    {
        await using var db = Db();
        var row = new TypesDecimal { Plain = 1.235m, Qty = 1, Ratio = 1 };

        await db.TypesDecimals.InsertAsync(row, Ct);
        var id = row.Id;
        var stored = await db.TypesDecimals.Where(d => d.Id == id).Select(d => d.Plain).SingleAsync(Ct);
        await db.TypesDecimals.Where(d => d.Id == id).ExecuteDeleteAsync(Ct);

        // Both databases round to the column's scale (SqlClient used to truncate the parameter to 1.23 first).
        Assert.Equal(1.24m, stored);
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlDecimalDefaultsTests(TypesPostgreSqlFixture fixture) : DecimalDefaultsTests(fixture);

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerDecimalDefaultsTests(TypesSqlServerFixture fixture) : DecimalDefaultsTests(fixture);
