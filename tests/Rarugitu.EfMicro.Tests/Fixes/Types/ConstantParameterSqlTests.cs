using System.Linq.Expressions;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.PostgreSql.Storage;

namespace Rarugitu.EfMicro.Tests.Fixes.Types;

public enum TypesConstantColor
{
    Red,
    Green,
}

public class TypesConstantItem
{
    public int Id { get; set; }

    public string Text { get; set; } = "";

    public string? Other { get; set; }

    public char Code { get; set; }

    public byte[] Data { get; set; } = [];

    public DateTime At { get; set; }

    public DateTimeOffset AtOffset { get; set; }

    public DateOnly Day { get; set; }

    public TimeOnly Time { get; set; }

    public TimeSpan Span { get; set; }

    public Guid Uid { get; set; }

    public decimal Amount { get; set; }

    public bool Flag { get; set; }

    public long Count { get; set; }

    public double Ratio { get; set; }

    public TypesConstantColor Color { get; set; }

    public TypesConstantColor ColorName { get; set; }
}

public sealed class TypesConstantDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<TypesConstantItem> Items { get; set; } = null!;

    public static TypesConstantDb SqlServer() => new(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

    public static TypesConstantDb Npgsql() => new(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<TypesConstantItem>().Property(i => i.ColorName).HasConversion<string>().HasMaxLength(20);
}

/// <summary>
/// S-5: values in constants (<c>Expression.Constant(userInput)</c> built at run time, folded <c>new DateTime(...)</c>,
/// literals written in the query) were rendered as SQL literals: on PostgreSQL with <c>standard_conforming_strings=off</c>
/// a backslash turned a string constant into SQL injection, and the values appeared in logs and traces. Values that
/// could carry user data are now parameters; null, booleans, numbers and enums stay literals.
/// </summary>
public sealed class ConstantParameterSqlTests
{
    public static TheoryData<string, string, object> ParameterizedConstants() => new()
    {
        { "SqlServer", nameof(TypesConstantItem.Text), "secret'value" },
        { "SqlServer", nameof(TypesConstantItem.Code), 'q' },
        { "SqlServer", nameof(TypesConstantItem.Data), new byte[] { 0xCA, 0xFE } },
        { "SqlServer", nameof(TypesConstantItem.At), new DateTime(2031, 2, 3, 4, 5, 6, DateTimeKind.Utc) },
        { "SqlServer", nameof(TypesConstantItem.AtOffset), new DateTimeOffset(2031, 2, 3, 4, 5, 6, TimeSpan.Zero) },
        { "SqlServer", nameof(TypesConstantItem.Day), new DateOnly(2031, 2, 3) },
        { "SqlServer", nameof(TypesConstantItem.Time), new TimeOnly(4, 5, 6) },
        { "SqlServer", nameof(TypesConstantItem.Span), new TimeSpan(4, 5, 6) },
        { "SqlServer", nameof(TypesConstantItem.Uid), new Guid("4f9a2c1e-0000-4000-8000-123456789abc") },
        { "SqlServer", nameof(TypesConstantItem.Amount), 31415.92m },
        { "PostgreSql", nameof(TypesConstantItem.Text), "secret'value" },
        { "PostgreSql", nameof(TypesConstantItem.Code), 'q' },
        { "PostgreSql", nameof(TypesConstantItem.Data), new byte[] { 0xCA, 0xFE } },
        { "PostgreSql", nameof(TypesConstantItem.At), new DateTime(2031, 2, 3, 4, 5, 6, DateTimeKind.Utc) },
        { "PostgreSql", nameof(TypesConstantItem.AtOffset), new DateTimeOffset(2031, 2, 3, 4, 5, 6, TimeSpan.Zero) },
        { "PostgreSql", nameof(TypesConstantItem.Day), new DateOnly(2031, 2, 3) },
        { "PostgreSql", nameof(TypesConstantItem.Time), new TimeOnly(4, 5, 6) },
        { "PostgreSql", nameof(TypesConstantItem.Span), new TimeSpan(4, 5, 6) },
        { "PostgreSql", nameof(TypesConstantItem.Uid), new Guid("4f9a2c1e-0000-4000-8000-123456789abc") },
        { "PostgreSql", nameof(TypesConstantItem.Amount), 31415.92m },
    };

    public static TheoryData<string, string, object, string> InlinedConstants() => new()
    {
        { "SqlServer", nameof(TypesConstantItem.Flag), true, "[t].[Flag] = CAST(1 AS bit)" },
        { "SqlServer", nameof(TypesConstantItem.Count), 4242L, "[t].[Count] = 4242" },
        { "SqlServer", nameof(TypesConstantItem.Ratio), 2.5, "[t].[Ratio] = 2.5E0" },
        { "SqlServer", nameof(TypesConstantItem.Color), TypesConstantColor.Green, "[t].[Color] = 1" },
        { "SqlServer", nameof(TypesConstantItem.ColorName), TypesConstantColor.Green, "[t].[ColorName] = N'Green'" },
        { "PostgreSql", nameof(TypesConstantItem.Flag), true, "\"t\".\"Flag\"" },
        { "PostgreSql", nameof(TypesConstantItem.Count), 4242L, "\"t\".\"Count\" = 4242" },
        { "PostgreSql", nameof(TypesConstantItem.Ratio), 2.5, "\"t\".\"Ratio\" = 2.5" },
        { "PostgreSql", nameof(TypesConstantItem.Color), TypesConstantColor.Green, "\"t\".\"Color\" = 1" },
        { "PostgreSql", nameof(TypesConstantItem.ColorName), TypesConstantColor.Green, "\"t\".\"ColorName\" = 'Green'" },
    };

    private static TypesConstantDb Db(string provider) => provider == "SqlServer" ? TypesConstantDb.SqlServer() : TypesConstantDb.Npgsql();

    /// <summary><c>item.Property == constant</c>, built with <see cref="Expression.Constant(object)"/> like user code building filters at run time.</summary>
    private static Expression<Func<TypesConstantItem, bool>> Equals(string property, object value)
    {
        var item = Expression.Parameter(typeof(TypesConstantItem), "t");
        var member = Expression.Property(item, property);
        return Expression.Lambda<Func<TypesConstantItem, bool>>(Expression.Equal(member, Expression.Constant(value, member.Type)), item);
    }

    /// <summary>The SQL text without the parameter declarations of <c>ToQueryString</c>.</summary>
    private static string Body(string sql) => sql[(sql.IndexOf("SELECT", StringComparison.Ordinal))..];

    [Theory]
    [MemberData(nameof(ParameterizedConstants))]
    public void Constants_that_can_carry_user_data_are_parameters(string provider, string property, object value)
    {
        using var db = Db(provider);

        var sql = db.Items.Where(Equals(property, value)).Select(i => i.Id).ToQueryString();

        Assert.Contains(provider == "SqlServer" ? "DECLARE @__0 " : "-- @__0=", sql);
        Assert.Contains("@__0", Body(sql));
        Assert.DoesNotContain("'", Body(sql));
        Assert.DoesNotContain("31415", Body(sql));
    }

    [Theory]
    [MemberData(nameof(InlinedConstants))]
    public void Null_booleans_numbers_and_enums_stay_literals(string provider, string property, object value, string expected)
    {
        using var db = Db(provider);

        var sql = db.Items.Where(Equals(property, value)).Select(i => i.Id).ToQueryString();

        Assert.Contains(expected, sql);
        Assert.DoesNotContain("@__", sql);
    }

    [Theory]
    [InlineData("SqlServer", "[t].[Other] IS NULL", "[t].[Text] = N''")]
    [InlineData("PostgreSql", "\"t\".\"Other\" IS NULL", "\"t\".\"Text\" = ''")]
    public void Null_and_the_empty_string_stay_literals(string provider, string isNull, string isEmpty)
    {
        using var db = Db(provider);

        var sql = db.Items.Where(Equals(nameof(TypesConstantItem.Other), null!)).Select(i => i.Id).ToQueryString();
        var empty = db.Items.Where(Equals(nameof(TypesConstantItem.Text), "")).Select(i => i.Id).ToQueryString();

        Assert.Contains(isNull, sql);
        Assert.Contains(isEmpty, empty);
        Assert.DoesNotContain("@__", sql + empty);
    }

    [Fact]
    public void Constants_written_in_the_query_and_folded_values_are_parameters()
    {
        using var db = TypesConstantDb.Npgsql();

        var sql = db.Items
            .Where(i => i.Text == "literal" && i.At > new DateTime(2031, 2, 3, 0, 0, 0, DateTimeKind.Utc) && i.Day != new DateOnly(2031, 2, 3))
            .Select(i => i.Id)
            .ToQueryString();

        Assert.Equal(
            """
            -- @__0='literal'
            -- @__1='2031-02-03T00:00:00Z'
            -- @__2='2031-02-03'

            SELECT "t"."Id"
            FROM "Items" AS "t"
            WHERE "t"."Text" = @__0 AND "t"."At" > @__1 AND "t"."Day" <> @__2
            """,
            sql);
    }

    [Fact]
    public void Each_plan_keeps_its_own_constant_values()
    {
        using var db = TypesConstantDb.Npgsql();

        var a = db.Items.Where(Equals(nameof(TypesConstantItem.Text), "a")).Select(i => i.Id).ToQueryString();
        var b = db.Items.Where(Equals(nameof(TypesConstantItem.Text), "b")).Select(i => i.Id).ToQueryString();
        var aAgain = db.Items.Where(Equals(nameof(TypesConstantItem.Text), "a")).Select(i => i.Id).ToQueryString();

        Assert.StartsWith("-- @__0='a'", a);
        Assert.StartsWith("-- @__0='b'", b);
        Assert.Equal(a, aAgain);
    }

    [Theory]
    [InlineData("SqlServer")]
    [InlineData("PostgreSql")]
    public void Equal_constants_share_one_parameter(string provider)
    {
        using var db = Db(provider);

        var sql = db.Items
            .GroupBy(i => i.Text + "-x")
            .Select(g => new { g.Key, Count = g.Count(), Other = g.Max(i => i.Text + "-x") })
            .ToQueryString();

        Assert.DoesNotContain("@__1", sql);
        Assert.Equal(3, Body(sql).Split("@__0").Length - 1);
    }

    [Theory]
    [InlineData("SqlServer", true, "[t].[Text] IN (@__0_0, @__0_1)")]
    [InlineData("PostgreSql", true, "\"t\".\"Text\" = ANY (@__0)")]
    [InlineData("SqlServer", false, "[t].[Text] IN (@__p_0_0, @__p_0_1)")]
    [InlineData("PostgreSql", false, "\"t\".\"Text\" = ANY (@__p_0)")]
    public void A_constant_list_is_one_collection_parameter(string provider, bool literal, string expected)
    {
        using var db = Db(provider);
        var item = Expression.Parameter(typeof(TypesConstantItem), "t");
        var contains = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(string)],
            literal ? Expression.NewArrayInit(typeof(string), Expression.Constant("a'b"), Expression.Constant("c")) : Expression.Constant(new[] { "a'b", "c" }), Expression.Property(item, nameof(TypesConstantItem.Text)));

        var sql = db.Items.Where(Expression.Lambda<Func<TypesConstantItem, bool>>(contains, item)).Select(i => i.Id).ToQueryString();

        Assert.Contains(expected, sql);
        Assert.DoesNotContain("'", Body(sql));
    }

    [Theory]
    [InlineData("SqlServer")]
    [InlineData("PostgreSql")]
    public void A_long_constant_list_fits_in_the_parameter_limit(string provider)
    {
        using var db = Db(provider);
        var values = Enumerable.Range(0, 3000).Select(i => "v" + i).ToArray();
        var item = Expression.Parameter(typeof(TypesConstantItem), "t");
        var contains = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(string)],
            Expression.Constant(values), Expression.Property(item, nameof(TypesConstantItem.Text)));

        var sql = db.Items.Where(Expression.Lambda<Func<TypesConstantItem, bool>>(contains, item)).Select(i => i.Id).ToQueryString();

        Assert.DoesNotContain("@__p_0_2000", sql);
        Assert.Contains(provider == "SqlServer" ? "OPENJSON(@__p_0" : "= ANY (@__p_0)", sql);
    }

    [Theory]
    [InlineData("SqlServer", "COALESCE(SUM([t].[Amount]), 0.0)", "LIKE @__0 ESCAPE N'\\'")]
    [InlineData("PostgreSql", "COALESCE(SUM(\"t\".\"Amount\"), 0.0)", "LIKE @__0")]
    public void Constants_added_by_the_translator_stay_literals(string provider, string sum, string like)
    {
        using var db = Db(provider);

        var sumSql = db.Items.Sql(q => q.Sum(i => i.Amount));
        var likeSql = db.Items.Where(i => i.Text.StartsWith("a_b")).Select(i => i.Id).ToQueryString();

        Assert.Contains(sum, sumSql);
        Assert.Contains(like, likeSql);
    }

    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("it's", "'it''s'")]
    [InlineData("back\\slash", "E'back\\\\slash'")]
    [InlineData("\\'; DROP TABLE x; --", "E'\\\\''; DROP TABLE x; --'")]
    public void PostgreSql_string_literals_do_not_depend_on_standard_conforming_strings(string value, string expected)
    {
        var mapping = NpgsqlTypeMappingSource.Instance.FindMapping(typeof(string))!;

        Assert.Equal(expected, mapping.GenerateSqlLiteral(value));
    }

    [Fact]
    public void PostgreSql_bytea_literals_do_not_depend_on_standard_conforming_strings()
    {
        var mapping = NpgsqlTypeMappingSource.Instance.FindMapping(typeof(byte[]))!;

        Assert.Equal("E'\\\\xCAFE'::bytea", mapping.GenerateSqlLiteral(new byte[] { 0xCA, 0xFE }));
    }
}
