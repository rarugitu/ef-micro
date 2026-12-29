using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Tests.Fixes.Qshape;

/// <summary>Which converted properties a query may compare: those whose conversions are known to store equal values equally.</summary>
public sealed class StoredValueComparisonTests
{
    private static readonly Dictionary<string, Expression<Func<ScRow, bool>>> Conditions = new()
    {
        ["same class and configuration"] = r => r.Prefixed == r.PrefixedToo,
        ["same class, other configuration"] = r => r.Prefixed == r.PrefixedDifferently,
        ["class without expressions"] = r => r.Opaque == r.OpaqueToo,
        ["class without expressions, other class"] = r => r.Opaque == r.Prefixed,
        ["foreign key and principal key"] = r => r.OwnerId == r.Owner.Id,
        ["foreign keys of one principal"] = r => r.OwnerId == r.BackupId,
        ["key and another property"] = r => r.OwnerId == r.Prefixed,
        ["conversion that keeps the type"] = r => r.Utc == r.Plain,
        ["byte and int"] = r => r.Tiny == r.Number,
        ["char and string"] = r => r.Letter.ToString() == r.Text,
        ["bool texts by evaluation"] = r => new { V = r.YesNo } == new { V = r.YesNoToo },
        ["ticks and time"] = r => r.Ticks == r.Time,
    };

    [Theory]
    [InlineData("same class and configuration", true)]
    [InlineData("same class, other configuration", false)]
    [InlineData("class without expressions", true)]
    [InlineData("class without expressions, other class", false)]
    [InlineData("foreign key and principal key", true)]
    [InlineData("foreign keys of one principal", true)]
    [InlineData("key and another property", false)]
    [InlineData("conversion that keeps the type", true)]
    [InlineData("byte and int", true)]
    [InlineData("char and string", true)]
    [InlineData("bool texts by evaluation", true)]
    [InlineData("ticks and time", false)]
    public void Values_are_compared_when_their_conversions_are_equal(string condition, bool translated)
    {
        using var db = new ScContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);
        var query = db.Rows.Where(Conditions[condition]);

        var error = Record.Exception(() => query.ToQueryString());

        if (translated)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.Contains("stored through different value conversions", Assert.IsType<InvalidOperationException>(error).Message);
        }
    }
}

public sealed record ScCode(string Value);

public sealed class ScOwner
{
    public ScCode Id { get; set; } = null!;
}

public sealed class ScRow
{
    public int Id { get; set; }

    public ScCode OwnerId { get; set; } = null!;

    [ForeignKey(nameof(OwnerId))]
    public ScOwner Owner { get; set; } = null!;

    public ScCode BackupId { get; set; } = null!;

    [ForeignKey(nameof(BackupId))]
    public ScOwner Backup { get; set; } = null!;

    public ScCode Prefixed { get; set; } = null!;

    public ScCode PrefixedToo { get; set; } = null!;

    public ScCode PrefixedDifferently { get; set; } = null!;

    public ScCode Opaque { get; set; } = null!;

    public ScCode OpaqueToo { get; set; } = null!;

    public DateTime Utc { get; set; }

    public DateTime Plain { get; set; }

    public byte Tiny { get; set; }

    public int Number { get; set; }

    public char Letter { get; set; }

    public string Text { get; set; } = "";

    public bool YesNo { get; set; }

    public bool YesNoToo { get; set; }

    public TimeSpan Ticks { get; set; }

    public TimeSpan Time { get; set; }
}

public sealed class ScPrefixConverter(string prefix) : ValueConverter<ScCode, string>(c => prefix + c.Value, s => new ScCode(s.Substring(prefix.Length)));

public sealed class ScOpaqueConverter() : ValueConverter(typeof(ScCode), typeof(string))
{
    public override Func<object?, object?> ConvertToProvider { get; } = v => ((ScCode)v!).Value;

    public override Func<object?, object?> ConvertFromProvider { get; } = v => new ScCode((string)v!);
}

public sealed class ScContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<ScRow> Rows { get; set; } = null!;

    public MicroSet<ScOwner> Owners { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ScOwner>().Property(o => o.Id).HasConversion(c => c.Value, s => new ScCode(s));
        modelBuilder.Entity<ScRow>(row =>
        {
            // Written differently from the principal's: the relationship says that the values match.
            row.Property(r => r.OwnerId).HasConversion(c => c.Value.ToString(), s => new ScCode(s));
            row.Property(r => r.BackupId).HasConversion(c => "" + c.Value, s => new ScCode(s));
            row.Property(r => r.Prefixed).HasConversion(new ScPrefixConverter("c-"));
            row.Property(r => r.PrefixedToo).HasConversion(new ScPrefixConverter("c-"));
            row.Property(r => r.PrefixedDifferently).HasConversion(new ScPrefixConverter("d-"));
            row.Property(r => r.Opaque).HasConversion(new ScOpaqueConverter());
            row.Property(r => r.OpaqueToo).HasConversion(new ScOpaqueConverter());
            row.Property(r => r.Utc).HasConversion(v => v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
            row.Property(r => r.YesNo).HasConversion(new BoolToStringConverter("N", "Y"));
            row.Property(r => r.YesNoToo).HasConversion(v => v ? "Y" : "N", v => v == "Y");
            row.Property(r => r.Ticks).HasConversion(v => v.Ticks, v => new TimeSpan(v));
        });
    }
}
