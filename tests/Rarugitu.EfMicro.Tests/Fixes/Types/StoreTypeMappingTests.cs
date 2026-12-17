using System.ComponentModel.DataAnnotations.Schema;
using System.Data;
using Microsoft.Data.SqlClient;
using Npgsql;
using NpgsqlTypes;
using Rarugitu.EfMicro.Metadata;
using Rarugitu.EfMicro.Storage;

namespace Rarugitu.EfMicro.Tests.Fixes.Types;

public enum TypesStoreMood
{
    Sad,
    Happy,
}

public class TypesStoreItem
{
    public int Id { get; set; }

    [Column(TypeName = "decimal(19,4)")]
    public decimal Amount { get; set; }

    public decimal Numeric { get; set; }

    public decimal Money { get; set; }

    public decimal SmallMoney { get; set; }

    public decimal Bare { get; set; }

    [Column(TypeName = "varchar(20)")]
    public string Ansi { get; set; } = "";

    public string AnsiFixed { get; set; } = "";

    public string Unicode { get; set; } = "";

    public string UnicodeFixed { get; set; } = "";

    public string Text { get; set; } = "";

    public string NText { get; set; } = "";

    public string AnsiMax { get; set; } = "";

    public DateTime Legacy { get; set; }

    public DateTime Small { get; set; }

    public DateTime Precise { get; set; }

    public DateTime Day { get; set; }

    public TimeSpan Time { get; set; }

    public byte[] Fixed { get; set; } = [];

    public string Other { get; set; } = "";
}

public sealed class TypesStoreSqlServerDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<TypesStoreItem> Items { get; set; } = null!;

    public static TypesStoreSqlServerDb Create() => new(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var item = modelBuilder.Entity<TypesStoreItem>();
        item.Property(i => i.Numeric).HasColumnType("numeric(10,3)");
        item.Property(i => i.Money).HasColumnType("money");
        item.Property(i => i.SmallMoney).HasColumnType("SMALLMONEY");
        item.Property(i => i.Bare).HasColumnType("decimal");
        item.Property(i => i.AnsiFixed).HasColumnType("char(4)");
        item.Property(i => i.Unicode).HasColumnType("nvarchar(20)");
        item.Property(i => i.UnicodeFixed).HasColumnType("nchar(4)");
        item.Property(i => i.Text).HasColumnType("text");
        item.Property(i => i.NText).HasColumnType("ntext");
        item.Property(i => i.AnsiMax).HasColumnType("varchar(max)");
        item.Property(i => i.Legacy).HasColumnType("datetime");
        item.Property(i => i.Small).HasColumnType("smalldatetime");
        item.Property(i => i.Precise).HasColumnType("datetime2(3)");
        item.Property(i => i.Day).HasColumnType("date");
        item.Property(i => i.Time).HasColumnType("time(3)");
        item.Property(i => i.Fixed).HasColumnType("binary(4)");
        item.Property(i => i.Other).HasColumnType("sysname");
    }
}

public class TypesStorePgItem
{
    public int Id { get; set; }

    public string Json { get; set; } = "";

    public string JsonText { get; set; } = "";

    public string Ci { get; set; } = "";

    [Column(TypeName = "timestamp without time zone")]
    public DateTime Local { get; set; }

    public DateTime LocalShort { get; set; }

    public DateTime Instant { get; set; }

    public DateTime Day { get; set; }

    public Guid Uid { get; set; }

    public string UidText { get; set; } = "";

    public decimal Amount { get; set; }

    public string Code { get; set; } = "";

    public string Fixed { get; set; } = "";

    public TypesStoreMood Mood { get; set; }
}

public sealed class TypesStorePgDb(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<TypesStorePgItem> Items { get; set; } = null!;

    public static TypesStorePgDb Create() => new(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var item = modelBuilder.Entity<TypesStorePgItem>();
        item.Property(i => i.Json).HasColumnType("jsonb");
        item.Property(i => i.JsonText).HasColumnType("json");
        item.Property(i => i.Ci).HasColumnType("citext");
        item.Property(i => i.LocalShort).HasColumnType("timestamp(3)");
        item.Property(i => i.Instant).HasColumnType("timestamptz");
        item.Property(i => i.Day).HasColumnType("date");
        item.Property(i => i.Uid).HasColumnType("uuid");
        item.Property(i => i.UidText).HasColumnType("uuid");
        item.Property(i => i.Amount).HasColumnType("numeric(10,3)");
        item.Property(i => i.Code).HasColumnType("varchar(10)");
        item.Property(i => i.Fixed).HasColumnType("char(4)");
        item.Property(i => i.Mood).HasConversion<string>().HasColumnType("types_mood");
    }
}

/// <summary>
/// S-3: <c>HasColumnType</c>/<c>[Column(TypeName)]</c> only renamed the store type: parameters kept the CLR type's
/// default (decimal(18,2), nvarchar, datetime2, text, timestamptz), so values were truncated or compared and written
/// as the wrong type. The store type name now selects the mapping and its parameter type.
/// </summary>
public sealed class StoreTypeMappingTests
{
    private static SqlParameter SqlServerParameter(string property, object? value)
    {
        using var db = TypesStoreSqlServerDb.Create();
        return (SqlParameter)db.Property<TypesStoreItem>(property).TypeMapping.CreateParameter(new SqlCommand(), "@p", value);
    }

    private static NpgsqlParameter PostgreSqlParameter(string property, object? value)
    {
        using var db = TypesStorePgDb.Create();
        return (NpgsqlParameter)db.Property<TypesStorePgItem>(property).TypeMapping.CreateParameter(new NpgsqlCommand(), "@p", value);
    }

    [Theory]
    [InlineData("decimal(19,4)", "decimal", 19, 4, false)]
    [InlineData("DECIMAL( 19 , 4 )", "decimal", 19, 4, false)]
    [InlineData("nvarchar(max)", "nvarchar", null, null, true)]
    [InlineData("timestamp(3) without time zone", "timestamp without time zone", 3, null, false)]
    [InlineData("Timestamp  With Time Zone", "timestamp with time zone", null, null, false)]
    [InlineData("jsonb", "jsonb", null, null, false)]
    public void Store_type_names_are_parsed(string storeType, string baseName, int? size, int? scale, bool isMax)
        => Assert.Equal(new StoreTypeName(baseName, size, scale, isMax), StoreTypeName.Parse(storeType));

    [Theory]
    [InlineData(nameof(TypesStoreItem.Amount), "1.5", 19, 4)]
    [InlineData(nameof(TypesStoreItem.Amount), "1.23456", 19, 5)]
    [InlineData(nameof(TypesStoreItem.Numeric), "12.345", 10, 3)]
    [InlineData(nameof(TypesStoreItem.Money), "12.34", 19, 4)]
    [InlineData(nameof(TypesStoreItem.SmallMoney), "12.34", 10, 4)]
    [InlineData(nameof(TypesStoreItem.Bare), "12", 18, 0)]
    [InlineData(nameof(TypesStoreItem.Bare), "12.5", 18, 1)]
    public void SqlServer_decimal_store_types_set_the_parameter_facets(string property, string value, int precision, int scale)
    {
        var parameter = SqlServerParameter(property, decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(SqlDbType.Decimal, parameter.SqlDbType);
        Assert.Equal((precision, scale), (parameter.Precision, parameter.Scale));
    }

    [Theory]
    [InlineData(nameof(TypesStoreItem.Ansi), "abc", SqlDbType.VarChar, 20)]
    [InlineData(nameof(TypesStoreItem.Ansi), "a string longer than twenty", SqlDbType.VarChar, 8000)]
    [InlineData(nameof(TypesStoreItem.AnsiFixed), "ab", SqlDbType.Char, 4)]
    [InlineData(nameof(TypesStoreItem.Unicode), "abc", SqlDbType.NVarChar, 20)]
    [InlineData(nameof(TypesStoreItem.UnicodeFixed), "ab", SqlDbType.NChar, 4)]
    [InlineData(nameof(TypesStoreItem.Text), "abc", SqlDbType.VarChar, 8000)]
    [InlineData(nameof(TypesStoreItem.NText), "abc", SqlDbType.NVarChar, 4000)]
    [InlineData(nameof(TypesStoreItem.AnsiMax), "abc", SqlDbType.VarChar, 8000)]
    public void SqlServer_character_store_types_set_the_parameter_type(string property, string value, SqlDbType type, int size)
    {
        var parameter = SqlServerParameter(property, value);

        Assert.Equal((type, size), (parameter.SqlDbType, parameter.Size));
    }

    [Theory]
    [InlineData(nameof(TypesStoreItem.Legacy), SqlDbType.DateTime)]
    [InlineData(nameof(TypesStoreItem.Small), SqlDbType.SmallDateTime)]
    [InlineData(nameof(TypesStoreItem.Precise), SqlDbType.DateTime2)]
    [InlineData(nameof(TypesStoreItem.Day), SqlDbType.Date)]
    public void SqlServer_date_time_store_types_set_the_parameter_type(string property, SqlDbType type)
    {
        var parameter = SqlServerParameter(property, new DateTime(2026, 7, 2, 23, 30, 5, 123));

        Assert.Equal(type, parameter.SqlDbType);
        Assert.Equal(0, parameter.Scale);
    }

    [Fact]
    public void SqlServer_binary_and_unknown_store_types()
    {
        var binary = SqlServerParameter(nameof(TypesStoreItem.Fixed), new byte[] { 1, 2 });
        var unknown = SqlServerParameter(nameof(TypesStoreItem.Other), "abc");

        Assert.Equal((SqlDbType.Binary, 4), (binary.SqlDbType, binary.Size));
        Assert.Equal(SqlDbType.NVarChar, unknown.SqlDbType);
    }

    [Fact]
    public void SqlServer_ToQueryString_declares_what_is_sent()
    {
        using var db = TypesStoreSqlServerDb.Create();
        var amount = 1.23456m;
        var ansi = "abc";
        var text = "abc";
        var legacy = new DateTime(2026, 7, 2, 23, 30, 5, 123).AddTicks(4567);
        var small = new DateTime(2026, 7, 2, 23, 30, 0);
        var precise = new DateTime(2026, 7, 2, 23, 30, 5, 123);
        var day = new DateTime(2026, 7, 2);
        var time = new TimeSpan(0, 1, 2, 3, 456);
        var money = 12.34m;
        var fixedValue = "ab";

        var sql = db.Items
            .Where(i => i.Amount == amount && i.Ansi == ansi && i.Text.Contains(text) && i.Legacy == legacy && i.Small == small
                        && i.Precise == precise && i.Day == day && i.Time == time && i.Money == money && i.AnsiFixed == fixedValue)
            .Select(i => i.Id)
            .ToQueryString();

        Assert.Contains("DECLARE @__amount_0 decimal(19,5) = 1.23456;", sql);
        Assert.Contains("DECLARE @__ansi_1 varchar(20) = 'abc';", sql);
        Assert.Contains("DECLARE @__text_2_contains varchar(8000) = '%abc%';", sql);
        Assert.Contains("DECLARE @__legacy_3 datetime = '2026-07-02T23:30:05.123';", sql);
        Assert.Contains("DECLARE @__small_4 smalldatetime = '2026-07-02T23:30:00';", sql);
        Assert.Contains("DECLARE @__precise_5 datetime2 = '2026-07-02T23:30:05.1230000';", sql);
        Assert.Contains("DECLARE @__day_6 date = '2026-07-02';", sql);
        Assert.Contains("DECLARE @__time_7 time = '01:02:03.456';", sql);
        Assert.Contains("DECLARE @__money_8 decimal(19,4) = 12.34;", sql);
        Assert.Contains("DECLARE @__fixedValue_9 char(4) = 'ab';", sql);
    }

    [Theory]
    [InlineData(nameof(TypesStorePgItem.Json), NpgsqlDbType.Jsonb)]
    [InlineData(nameof(TypesStorePgItem.JsonText), NpgsqlDbType.Json)]
    [InlineData(nameof(TypesStorePgItem.Ci), NpgsqlDbType.Unknown)]
    [InlineData(nameof(TypesStorePgItem.UidText), NpgsqlDbType.Unknown)]
    [InlineData(nameof(TypesStorePgItem.Code), NpgsqlDbType.Varchar)]
    [InlineData(nameof(TypesStorePgItem.Fixed), NpgsqlDbType.Char)]
    public void PostgreSql_string_store_types_set_the_parameter_type(string property, NpgsqlDbType type)
        => Assert.Equal(type, PostgreSqlParameter(property, "x").NpgsqlDbType);

    [Fact]
    public void PostgreSql_native_enum_names_are_sent_untyped()
        => Assert.Equal(NpgsqlDbType.Unknown, PostgreSqlParameter(nameof(TypesStorePgItem.Mood), TypesStoreMood.Happy).NpgsqlDbType);

    [Theory]
    [InlineData(nameof(TypesStorePgItem.Local), NpgsqlDbType.Timestamp)]
    [InlineData(nameof(TypesStorePgItem.LocalShort), NpgsqlDbType.Timestamp)]
    [InlineData(nameof(TypesStorePgItem.Instant), NpgsqlDbType.TimestampTz)]
    [InlineData(nameof(TypesStorePgItem.Day), NpgsqlDbType.Date)]
    public void PostgreSql_date_time_store_types_set_the_parameter_type(string property, NpgsqlDbType type)
    {
        var value = type == NpgsqlDbType.TimestampTz ? new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc) : new DateTime(2026, 7, 2);

        Assert.Equal(type, PostgreSqlParameter(property, value).NpgsqlDbType);
    }

    [Fact]
    public void PostgreSql_timestamp_without_time_zone_takes_local_values_and_refuses_UTC()
    {
        var unspecified = new DateTime(2026, 7, 2, 23, 30, 5);

        var parameter = PostgreSqlParameter(nameof(TypesStorePgItem.Local), unspecified);
        var error = Assert.Throws<InvalidOperationException>(() => PostgreSqlParameter(nameof(TypesStorePgItem.Local), DateTime.SpecifyKind(unspecified, DateTimeKind.Utc)));

        Assert.Equal(unspecified, parameter.Value);
        Assert.Equal(DateTimeKind.Unspecified, ((DateTime)parameter.Value!).Kind);
        Assert.StartsWith("EF Micro:", error.Message);
        Assert.Contains("Kind=Utc", error.Message);
    }

    [Fact]
    public void PostgreSql_literals_and_lists_follow_the_store_type()
    {
        using var db = TypesStorePgDb.Create();
        List<TypesStoreMood> moods = [TypesStoreMood.Happy];
        List<string> names = ["a"];

        var moodSql = db.Items.Where(i => moods.Contains(i.Mood)).Select(i => i.Id).ToQueryString();
        var ciSql = db.Items.Where(i => names.Contains(i.Ci)).Select(i => i.Id).ToQueryString();
        var local = db.Property<TypesStorePgItem>(nameof(TypesStorePgItem.Local)).TypeMapping.GenerateSqlLiteral(new DateTime(2026, 7, 2, 23, 30, 5));
        var day = db.Property<TypesStorePgItem>(nameof(TypesStorePgItem.Day)).TypeMapping.GenerateSqlLiteral(new DateTime(2026, 7, 2));

        Assert.Contains("\"t\".\"Mood\" = ANY (CAST(@__moods_0 AS types_mood[]))", moodSql);
        Assert.Contains("\"t\".\"Ci\" = ANY (CAST(@__names_0 AS citext[]))", ciSql);
        Assert.Equal("TIMESTAMP '2026-07-02 23:30:05'", local);
        Assert.Equal("DATE '2026-07-02'", day);
    }

    [Fact]
    public void Store_types_keep_the_configured_name()
    {
        using var db = TypesStoreSqlServerDb.Create();

        Assert.Equal("SMALLMONEY", db.Property<TypesStoreItem>(nameof(TypesStoreItem.SmallMoney)).TypeMapping.StoreType);
        Assert.Equal("sysname", db.Property<TypesStoreItem>(nameof(TypesStoreItem.Other)).TypeMapping.StoreType);
    }
}
