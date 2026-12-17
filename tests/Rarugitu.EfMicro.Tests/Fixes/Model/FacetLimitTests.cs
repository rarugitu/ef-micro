using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>
/// M-12: a precision or scale is accepted only where the store type takes one, within the provider's limits; maximum text
/// lengths and configured character/binary store types are checked against the provider's limits; <c>~</c> on a value
/// stored through a converter in a non-integer column is a translation error.
/// </summary>
public class FacetLimitTests
{
    [Theory]
    [InlineData(1, "The property 'MflRow.Text' of type 'String' is configured with a precision (10), but its store type takes none. A precision applies to decimal, date and time (fractional seconds) and floating-point values: remove it, or use HasMaxLength to limit the length.")]
    [InlineData(2, "The property 'MflRow.Count' of type 'Int32' is configured with a precision (5), but its store type takes none.")]
    [InlineData(3, "The property 'MflRow.Status' of type 'MflStatus' stored as 'String' is configured with a precision (5), but its store type takes none.")]
    [InlineData(4, "The property 'MflRow.Big' of type 'UInt64' is configured with a precision (25), but its store type takes none.")]
    [InlineData(5, "The scale of 'MflRow.When' is 2, but only decimal values take a scale and the property is of type 'DateTime'. Remove the scale (HasPrecision(precision) without a scale).")]
    [InlineData(6, "The precision of 'MflRow.When' is -1; the fractional-seconds precision of a date or time type must be at least 0.")]
    [InlineData(7, "The precision of 'MflRow.Ratio' is 10; a 'Double' takes a precision from 25 to 53 (float(n) is a 4-byte real for n up to 24 and an 8-byte double precision from 25 to 53).")]
    [InlineData(8, "The precision of 'MflRow.Single' is 25; a 'Single' takes a precision from 1 to 24")]
    [InlineData(9, "The property 'MflRow.Day' of type 'DateOnly' is configured with a precision (3), but its store type takes none.")]
    [InlineData(10, "The property 'MflRow.Id' of type 'Guid' is configured with a precision (3), but its store type takes none.")]
    public void A_precision_on_a_type_without_one_is_a_model_error(int variant, string expected)
    {
        foreach (var postgres in new[] { true, false })
        {
            Assert.Contains(expected, ModelFixHelpers.ModelError(o => MflDb.Create(o, variant), postgres), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_precision_on_a_ulong_is_not_also_reported_as_a_decimal_limit()
    {
        var message = ModelFixHelpers.ModelError(o => MflDb.Create(o, 11));

        Assert.Contains("The property 'MflRow.Big' of type 'UInt64' is configured with a precision (39)", message, StringComparison.Ordinal);
        Assert.DoesNotContain("decimal columns allow at most 38", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Precisions_of_decimal_date_time_and_floating_point_types_build(bool postgres)
    {
        using var db = MflDb.Create(ModelFixHelpers.Options(postgres), 0);
        var type = db.Model.FindEntityType(typeof(MflRow))!;

        Assert.Equal((10, 2), (type.FindProperty(nameof(MflRow.Amount))!.Precision, type.FindProperty(nameof(MflRow.Amount))!.Scale));
        Assert.Equal(0, type.FindProperty(nameof(MflRow.When))!.Precision);
        Assert.Equal(6, type.FindProperty(nameof(MflRow.At))!.Precision);
        Assert.Equal(3, type.FindProperty(nameof(MflRow.Time))!.Precision);
        Assert.Equal(6, type.FindProperty(nameof(MflRow.Span))!.Precision);
        Assert.Equal(53, type.FindProperty(nameof(MflRow.Ratio))!.Precision);
        Assert.Equal(24, type.FindProperty(nameof(MflRow.Single))!.Precision);
        Assert.Equal(12, type.FindProperty(nameof(MflRow.Price))!.Precision);
    }

    [Fact]
    public void Fractional_seconds_precision_is_limited_by_the_provider()
    {
        using (var sqlServer = MflDb.Create(ModelFixHelpers.Options(), 12))
        {
            Assert.Equal(7, sqlServer.Model.FindEntityType(typeof(MflRow))!.FindProperty(nameof(MflRow.When))!.Precision);
        }

        Assert.Contains(
            "The precision of 'MflRow.When' is 7; PostgreSQL timestamp, time and interval columns allow a fractional-seconds precision of at most 6.",
            ModelFixHelpers.ModelError(o => MflDb.Create(o, 12), postgres: true),
            StringComparison.Ordinal);
        Assert.Contains(
            "The precision of 'MflRow.Span' is 8; SQL Server datetime2, datetimeoffset and time columns allow a fractional-seconds precision of at most 7.",
            ModelFixHelpers.ModelError(o => MflDb.Create(o, 13)),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_maximum_length_above_the_SQL_Server_limit_maps_to_max()
    {
        using var db = MflDb.Create(ModelFixHelpers.Options(), 14);
        var type = db.Model.FindEntityType(typeof(MflRow))!;

        Assert.Equal("nvarchar(max)", type.FindProperty(nameof(MflRow.Text))!.TypeMapping.StoreType);
        Assert.Equal("varchar(max)", type.FindProperty(nameof(MflRow.Ansi))!.TypeMapping.StoreType);
        Assert.Equal("varbinary(max)", type.FindProperty(nameof(MflRow.Data))!.TypeMapping.StoreType);
        Assert.Equal("varchar(8000)", type.FindProperty(nameof(MflRow.Code))!.TypeMapping.StoreType);
    }

    [Fact]
    public void A_maximum_length_above_the_PostgreSQL_limit_is_a_model_error()
    {
        using (var valid = MflDb.Create(ModelFixHelpers.Options(postgres: true), 14))
        {
            Assert.Equal("character varying(10485760)", valid.Model.FindEntityType(typeof(MflRow))!.FindProperty(nameof(MflRow.Ansi))!.TypeMapping.StoreType);
        }

        var message = ModelFixHelpers.ModelError(o => MflDb.Create(o, 15), postgres: true);
        Assert.Contains(
            "The maximum length of 'MflRow.Text' is 10485761; PostgreSQL character varying columns allow at most 10485760. Leave the length unset to map the property to text.",
            message,
            StringComparison.Ordinal);

        using var sqlServer = MflDb.Create(ModelFixHelpers.Options(), 15);
        Assert.Equal("nvarchar(max)", sqlServer.Model.FindEntityType(typeof(MflRow))!.FindProperty(nameof(MflRow.Text))!.TypeMapping.StoreType);
    }

    [Fact]
    public void A_configured_store_type_longer_than_the_provider_allows_is_a_model_error()
    {
        var sqlServer = ModelFixHelpers.ModelError(o => MflDb.Create(o, 16));
        Assert.Contains("The store type 'nvarchar(5000)' of 'MflRow.Text' is not a valid SQL Server type: 'nvarchar' takes a length from 1 to 4000 characters; use (max) for longer values.", sqlServer, StringComparison.Ordinal);
        Assert.Contains("The store type 'VARBINARY(9000)' of 'MflRow.Data' is not a valid SQL Server type: 'varbinary' takes a length from 1 to 8000 bytes; use (max) for longer values.", sqlServer, StringComparison.Ordinal);
        Assert.Contains("The store type 'char(max)' of 'MflRow.Code' is not a valid SQL Server type: the fixed-length type 'char' has no (max)", sqlServer, StringComparison.Ordinal);
        Assert.DoesNotContain("MflRow.Ansi", sqlServer, StringComparison.Ordinal);

        var postgres = ModelFixHelpers.ModelError(o => MflDb.Create(o, 17), postgres: true);
        Assert.Contains("The store type 'varchar(10485761)' of 'MflRow.Text' is not a valid PostgreSQL type: character types take a length from 1 to 10485760. Use text for longer values.", postgres, StringComparison.Ordinal);
        Assert.Contains("The store type 'character(0)' of 'MflRow.Code' is not a valid PostgreSQL type", postgres, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bitwise_complement_of_a_value_stored_in_a_non_integer_column_is_a_translation_error(bool postgres)
    {
        using var db = MflDb.Create(ModelFixHelpers.Options(postgres), 0);

        var flags = Assert.Throws<InvalidOperationException>(() => db.Rows.Where(r => (~r.Perms & MflPerms.Write) == 0).ToQueryString());
        var number = Assert.Throws<InvalidOperationException>(() => db.Rows.Where(r => ~r.Coded == -1).ToQueryString());
        var widened = Assert.Throws<InvalidOperationException>(() => db.Rows.Where(r => ~r.Big == 0).ToQueryString());

        foreach (var error in new[] { flags, number, widened })
        {
            Assert.Contains(
                "the bitwise complement operator (~) cannot be applied to a value stored through a value converter in a non-integer column (e.g. an enum stored as text).",
                error.Message,
                StringComparison.Ordinal);
        }

        // An integer column (also an enum stored as its number) keeps ~.
        Assert.Contains("~", db.Rows.Where(r => ~r.Count == -1).ToQueryString(), StringComparison.Ordinal);
        Assert.Contains("~", db.Rows.Where(r => (~r.Plain & MflPerms.Write) == 0).ToQueryString(), StringComparison.Ordinal);
    }
}

public enum MflStatus
{
    Open,
    Closed,
}

[Flags]
public enum MflPerms
{
    None = 0,
    Read = 1,
    Write = 2,
}

public class MflRow
{
    public Guid Id { get; set; }

    public string? Text { get; set; }

    public string? Ansi { get; set; }

    public string? Code { get; set; }

    public byte[]? Data { get; set; }

    public int Count { get; set; }

    public int Coded { get; set; }

    public MflStatus Status { get; set; }

    public MflPerms Perms { get; set; }

    public MflPerms Plain { get; set; }

    public ulong Big { get; set; }

    public decimal Amount { get; set; }

    public MflMoney Price { get; set; }

    public DateTime When { get; set; }

    public DateTimeOffset At { get; set; }

    public TimeOnly Time { get; set; }

    public TimeSpan Span { get; set; }

    public DateOnly Day { get; set; }

    public double Ratio { get; set; }

    public float Single { get; set; }
}

public readonly record struct MflMoney(decimal Value);

/// <summary>The model is cached per context type, so each variant is its own type.</summary>
public abstract class MflDb(MicroContextOptions options, int variant) : MicroContext(options)
{
    public MicroSet<MflRow> Rows { get; set; } = null!;

    public static MflDb Create(MicroContextOptions options, int variant)
        => variant switch
        {
            0 => new MflDb0(options),
            1 => new MflDb1(options),
            2 => new MflDb2(options),
            3 => new MflDb3(options),
            4 => new MflDb4(options),
            5 => new MflDb5(options),
            6 => new MflDb6(options),
            7 => new MflDb7(options),
            8 => new MflDb8(options),
            9 => new MflDb9(options),
            10 => new MflDb10(options),
            11 => new MflDb11(options),
            12 => new MflDb12(options),
            13 => new MflDb13(options),
            14 => new MflDb14(options),
            15 => new MflDb15(options),
            16 => new MflDb16(options),
            _ => new MflDb17(options),
        };

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<MflRow>(row =>
        {
            row.Property(r => r.Status).HasConversion<string>();
            row.Property(r => r.Perms).HasConversion<string>();
            row.Property(r => r.Coded).HasConversion(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture), v => int.Parse(v, System.Globalization.CultureInfo.InvariantCulture));
            row.Property(r => r.Price).HasConversion(v => v.Value, v => new MflMoney(v)).HasPrecision(12, 4);
            row.Property(r => r.Amount).HasPrecision(10, 2);
            row.Property(r => r.When).HasPrecision(0);
            row.Property(r => r.At).HasPrecision(6);
            row.Property(r => r.Time).HasPrecision(3);
            row.Property(r => r.Span).HasPrecision(6);
            row.Property(r => r.Ratio).HasPrecision(53);
            row.Property(r => r.Single).HasPrecision(24);
            switch (variant)
            {
                case 1: row.Property(r => r.Text).HasPrecision(10); break;
                case 2: row.Property(r => r.Count).HasPrecision(5); break;
                case 3: row.Property(r => r.Status).HasPrecision(5); break;
                case 4: row.Property(r => r.Big).HasPrecision(25); break;
                case 5: row.Property(r => r.When).HasPrecision(3, 2); break;
                case 6: row.Property(r => r.When).HasPrecision(-1); break;
                case 7: row.Property(r => r.Ratio).HasPrecision(10); break;
                case 8: row.Property(r => r.Single).HasPrecision(25); break;
                case 9: row.Property(r => r.Day).HasPrecision(3); break;
                case 10: row.Property(r => r.Id).HasPrecision(3); break;
                case 11: row.Property(r => r.Big).HasPrecision(39); break;
                case 12: row.Property(r => r.When).HasPrecision(7); break;
                case 13: row.Property(r => r.Span).HasPrecision(8); break;
                case 14:
                    row.Property(r => r.Text).HasMaxLength(5000);
                    row.Property(r => r.Ansi).HasMaxLength(10485760).IsUnicode(false);
                    row.Property(r => r.Data).HasMaxLength(9000);
                    row.Property(r => r.Code).HasMaxLength(8000).IsUnicode(false);
                    break;
                case 15: row.Property(r => r.Text).HasMaxLength(10485761); break;
                case 16:
                    row.Property(r => r.Text).HasColumnType("nvarchar(5000)");
                    row.Property(r => r.Data).HasColumnType("VARBINARY(9000)");
                    row.Property(r => r.Code).HasColumnType("char(max)");
                    row.Property(r => r.Ansi).HasColumnType("varchar(8000)");
                    break;
                case 17:
                    row.Property(r => r.Text).HasColumnType("varchar(10485761)");
                    row.Property(r => r.Code).HasColumnType("character(0)");
                    break;
            }
        });
}

public sealed class MflDb0(MicroContextOptions options) : MflDb(options, 0);

public sealed class MflDb1(MicroContextOptions options) : MflDb(options, 1);

public sealed class MflDb2(MicroContextOptions options) : MflDb(options, 2);

public sealed class MflDb3(MicroContextOptions options) : MflDb(options, 3);

public sealed class MflDb4(MicroContextOptions options) : MflDb(options, 4);

public sealed class MflDb5(MicroContextOptions options) : MflDb(options, 5);

public sealed class MflDb6(MicroContextOptions options) : MflDb(options, 6);

public sealed class MflDb7(MicroContextOptions options) : MflDb(options, 7);

public sealed class MflDb8(MicroContextOptions options) : MflDb(options, 8);

public sealed class MflDb9(MicroContextOptions options) : MflDb(options, 9);

public sealed class MflDb10(MicroContextOptions options) : MflDb(options, 10);

public sealed class MflDb11(MicroContextOptions options) : MflDb(options, 11);

public sealed class MflDb12(MicroContextOptions options) : MflDb(options, 12);

public sealed class MflDb13(MicroContextOptions options) : MflDb(options, 13);

public sealed class MflDb14(MicroContextOptions options) : MflDb(options, 14);

public sealed class MflDb15(MicroContextOptions options) : MflDb(options, 15);

public sealed class MflDb16(MicroContextOptions options) : MflDb(options, 16);

public sealed class MflDb17(MicroContextOptions options) : MflDb(options, 17);
