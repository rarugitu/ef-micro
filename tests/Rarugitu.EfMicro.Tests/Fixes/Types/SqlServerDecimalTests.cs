using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.Data.SqlClient;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Tests.Fixes.Types;

public class TypesDecimalItem
{
    public int Id { get; set; }

    /// <summary>No precision: decimal(18,2), like EF Core.</summary>
    public decimal Plain { get; set; }

    [Precision(19, 4)]
    public decimal Exact { get; set; }

    public int Qty { get; set; }

    public long Big { get; set; }

    public double Ratio { get; set; }

    public float Single { get; set; }
}

public sealed class TypesDecimalDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<TypesDecimalItem> Items { get; set; } = null!;

    public static TypesDecimalDb SqlServer() => new(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

    public static TypesDecimalDb Npgsql() => new(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);
}

/// <summary>
/// S-3 (SQL Server decimal defaults): parameters were sent with the mapping's precision and scale, so SqlClient
/// truncated 1.23456 to 1.23 in comparisons, arithmetic and writes, and <c>(decimal)x</c> was cast to decimal(18,2).
/// </summary>
public sealed class SqlServerDecimalTests
{
    private static SqlParameter Parameter(string property, decimal value)
    {
        using var db = TypesDecimalDb.SqlServer();
        var mapping = db.Property<TypesDecimalItem>(property).TypeMapping;
        return (SqlParameter)mapping.CreateParameter(new SqlCommand(), "@p", value);
    }

    [Theory]
    [InlineData(nameof(TypesDecimalItem.Plain), "1.5", 18, 2)]
    [InlineData(nameof(TypesDecimalItem.Plain), "1.2300", 18, 2)]
    [InlineData(nameof(TypesDecimalItem.Plain), "1.23456", 18, 5)]
    [InlineData(nameof(TypesDecimalItem.Plain), "-0.000001", 18, 6)]
    [InlineData(nameof(TypesDecimalItem.Plain), "12345678901234567.89", 19, 2)]
    [InlineData(nameof(TypesDecimalItem.Plain), "79228162514264337593543950335", 31, 2)]
    [InlineData(nameof(TypesDecimalItem.Exact), "1.2", 19, 4)]
    [InlineData(nameof(TypesDecimalItem.Exact), "0.123456", 19, 6)]
    public void Parameters_keep_every_digit_of_the_value(string property, string value, int precision, int scale)
    {
        var parameter = Parameter(property, decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(precision, parameter.Precision);
        Assert.Equal(scale, parameter.Scale);
    }

    [Fact]
    public void Column_keeps_the_EF_Core_default_decimal_18_2()
    {
        using var db = TypesDecimalDb.SqlServer();

        Assert.Equal("decimal(18,2)", db.Property<TypesDecimalItem>(nameof(TypesDecimalItem.Plain)).TypeMapping.StoreType);
        Assert.Equal("decimal(19,4)", db.Property<TypesDecimalItem>(nameof(TypesDecimalItem.Exact)).TypeMapping.StoreType);
    }

    [Fact]
    public void ToQueryString_declares_the_facets_that_are_sent()
    {
        using var db = TypesDecimalDb.SqlServer();
        var rate = 0.12345m;
        var price = 2.5m;

        var sql = db.Items.Where(i => i.Qty * rate > i.Plain && i.Plain == price).Select(i => i.Id).ToQueryString();

        Assert.Contains("DECLARE @__rate_0 decimal(18,5) = 0.12345;", sql);
        Assert.Contains("DECLARE @__price_1 decimal(18,2) = 2.5;", sql);
    }

    [Fact]
    public void Decimal_casts_do_not_drop_digits()
    {
        using var db = TypesDecimalDb.SqlServer();

        var sql = db.Items.Select(i => new { A = (decimal)i.Qty, B = (decimal)i.Big, C = (decimal)i.Ratio, D = (decimal)i.Single }).ToQueryString();

        Assert.Contains("CAST([t].[Qty] AS decimal(10,0)) AS [A]", sql);
        Assert.Contains("CAST([t].[Big] AS decimal(19,0)) AS [B]", sql);
        Assert.Contains("CAST([t].[Ratio] AS decimal(38,18)) AS [C]", sql);
        Assert.Contains("CAST([t].[Single] AS decimal(38,18)) AS [D]", sql);
        Assert.DoesNotContain("decimal(18,2)", sql);
    }

    [Fact]
    public void PostgreSql_decimal_casts_are_unconstrained_numeric()
    {
        using var db = TypesDecimalDb.Npgsql();

        var sql = db.Items.Select(i => (decimal)i.Ratio).ToQueryString();

        Assert.Contains("CAST(\"t\".\"Ratio\" AS numeric)", sql);
    }
}
