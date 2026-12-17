using System.Diagnostics;
using System.Linq.Expressions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

/// <summary>
/// S-5: constants that could carry user data (strings, characters, binary, date/time values, <see cref="Guid"/>,
/// <see langword="decimal"/>) are sent as parameters. Each is compared with the row holding the same value, so the
/// parameter types must match the columns on both databases; logs and traces must not show the values.
/// </summary>
public abstract class ConstantParameterTests(TypesFixture fixture)
{
    private static readonly TypesValue[] Seed =
    [
        new()
        {
            Id = 1, Text = "alpha", Code = 'a', Data = [0xCA, 0xFE], At = new DateTime(2031, 2, 3, 4, 5, 6, DateTimeKind.Utc),
            AtOffset = new DateTimeOffset(2031, 2, 3, 4, 5, 6, TimeSpan.Zero), Day = new DateOnly(2031, 2, 3), Time = new TimeOnly(4, 5, 6),
            Span = TimeSpan.FromHours(1), Uid = new Guid("4f9a2c1e-0000-4000-8000-000000000001"), Amount = 10.5m,
        },
        new()
        {
            Id = 2, Text = "it's a \\ back", Code = 'b', Data = [0x01, 0x02], At = new DateTime(2031, 2, 3, 4, 5, 6, 500, DateTimeKind.Utc),
            AtOffset = new DateTimeOffset(2031, 2, 3, 7, 5, 6, TimeSpan.FromHours(2)), Day = new DateOnly(2031, 2, 4), Time = new TimeOnly(4, 5, 6, 250),
            Span = new TimeSpan(2, 0, 30), Uid = new Guid("4f9a2c1e-0000-4000-8000-000000000002"), Amount = 1.2345m,
        },
    ];

    protected TypesFixture Fixture { get; } = fixture;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TypesValueDb Db(Action<MicroContextOptionsBuilder<TypesValueDb>>? configure = null) => new(Fixture.Options(configure));

    private static Expression<Func<TypesValue, bool>> Compare(string property, ExpressionType comparison, object value)
    {
        var row = Expression.Parameter(typeof(TypesValue), "v");
        var member = Expression.Property(row, property);
        return Expression.Lambda<Func<TypesValue, bool>>(Expression.MakeBinary(comparison, member, Expression.Constant(value, member.Type)), row);
    }

    public static TheoryData<string> Properties() =>
    [
        nameof(TypesValue.Text), nameof(TypesValue.Code), nameof(TypesValue.Data), nameof(TypesValue.At), nameof(TypesValue.AtOffset),
        nameof(TypesValue.Day), nameof(TypesValue.Time), nameof(TypesValue.Span), nameof(TypesValue.Uid), nameof(TypesValue.Amount),
    ];

    [Theory]
    [MemberData(nameof(Properties))]
    public async Task A_constant_matches_the_row_with_its_value(string property)
    {
        await using var db = Db();
        var getter = typeof(TypesValue).GetProperty(property)!;

        foreach (var row in Seed)
        {
            var value = getter.GetValue(row)!;
            var ids = await db.TypesValues.Where(Compare(property, ExpressionType.Equal, value)).Select(v => v.Id).ToListAsync(Ct);

            Assert.Equal([row.Id], ids);
        }
    }

    [Theory]
    [MemberData(nameof(Properties))]
    public async Task A_constant_orders_like_its_value(string property)
    {
        if (property is nameof(TypesValue.Data) or nameof(TypesValue.Uid) or nameof(TypesValue.Text))
        {
            return; // Byte, GUID and collation orders differ between .NET and the databases.
        }

        await using var db = Db();
        var getter = typeof(TypesValue).GetProperty(property)!;
        var pivot = getter.GetValue(Seed[1])!;

        var ids = await db.TypesValues.Where(Compare(property, ExpressionType.LessThan, pivot)).Select(v => v.Id).ToListAsync(Ct);

        Assert.Equal(Seed.AsQueryable().Where(Compare(property, ExpressionType.LessThan, pivot)).Select(v => v.Id), ids);
    }

    [Fact]
    public async Task Folded_values_and_constant_lists_are_parameters()
    {
        await using var db = Db();

        var at = await db.TypesValues.Where(v => v.At == new DateTime(2031, 2, 3, 4, 5, 6, DateTimeKind.Utc)).Select(v => v.Id).ToListAsync(Ct);
        var texts = await db.TypesValues.Where(v => new[] { "alpha", "it's a \\ back", "none" }.Contains(v.Text)).OrderBy(v => v.Id).Select(v => v.Id).ToListAsync(Ct);
        var notIn = await db.TypesValues.Where(v => !new[] { "alpha" }.Contains(v.Text)).Select(v => v.Id).ToListAsync(Ct);

        Assert.Equal([1], at);
        Assert.Equal([1, 2], texts);
        Assert.Equal([2], notIn);
    }

    [Fact]
    public async Task A_long_constant_list_is_sent_as_one_collection()
    {
        await using var db = Db();
        var values = Enumerable.Range(0, 2500).Select(i => "value " + i).Append("alpha").ToArray();
        var row = Expression.Parameter(typeof(TypesValue), "v");
        var contains = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(string)], Expression.Constant(values), Expression.Property(row, nameof(TypesValue.Text)));

        var ids = await db.TypesValues.Where(Expression.Lambda<Func<TypesValue, bool>>(contains, row)).Select(v => v.Id).ToListAsync(Ct);

        Assert.Equal([1], ids);
    }

    [Fact]
    public async Task Constants_in_writes_and_write_filters_are_parameters()
    {
        await using var db = new TypesFilteredValueDb(Fixture.Options<TypesFilteredValueDb>());
        var first = Copy(Seed[0]);
        var second = Copy(Seed[1]);

        var visible = await db.TypesValues.Select(v => v.Id).ToListAsync(Ct);
        await db.TypesValues.UpdateAsync(first, Ct);
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.TypesValues.UpdateAsync(second, Ct));
        var updated = await db.TypesValues.Where(v => v.Id == 1)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.Text, "alpha").SetProperty(v => v.At, new DateTime(2031, 2, 3, 4, 5, 6, DateTimeKind.Utc)), Ct);

        Assert.Equal([1], visible);
        Assert.Equal(1, updated);
        Assert.Equal("alpha", await Fixture.ScalarAsync($"SELECT {Fixture.Q("Text")} FROM {Fixture.Q("TypesValues")} WHERE {Fixture.Q("Id")} = 1", Ct));
    }

    private static TypesValue Copy(TypesValue row) => new()
    {
        Id = row.Id, Text = row.Text, Code = row.Code, Data = row.Data, At = row.At, AtOffset = row.AtOffset, Day = row.Day, Time = row.Time,
        Span = row.Span, Uid = row.Uid, Amount = row.Amount,
    };

    [Fact]
    public async Task Constant_values_are_not_in_logs_or_traces()
    {
        const string secret = "top secret 4711";
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        var activities = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Rarugitu.EfMicro",
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => { lock (activities) { activities.Add(a); } },
        };
        ActivitySource.AddActivityListener(listener);
        await using var db = Db(b => b.UseLoggerFactory(loggerFactory));

        var ids = await db.TypesValues.Where(Compare(nameof(TypesValue.Text), ExpressionType.Equal, secret)).Select(v => v.Id).ToListAsync(Ct);

        string[] texts;
        lock (activities)
        {
            texts = [.. activities.Select(a => a.GetTagItem("db.query.text") as string).OfType<string>().Where(t => t.Contains("TypesValues", StringComparison.Ordinal))];
        }

        var executed = logs.Messages.Select(m => m.Message).Where(m => m.Contains("TypesValues", StringComparison.Ordinal)).ToArray();
        Assert.Empty(ids);
        Assert.NotEmpty(executed);
        Assert.NotEmpty(texts);
        Assert.All(executed, m => Assert.DoesNotContain("4711", m));
        Assert.Contains(executed, m => m.Contains("@__0='?'", StringComparison.Ordinal));
        Assert.All(texts, t => Assert.DoesNotContain("4711", t));
    }
}

[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlConstantParameterTests(TypesPostgreSqlFixture fixture) : ConstantParameterTests(fixture)
{
    /// <summary>A data source whose sessions read backslashes in string literals as escapes (the pre-9.1 default).</summary>
    private NpgsqlDataSource NonConformingDataSource()
        => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Options = "-c standard_conforming_strings=off" }.ConnectionString);

    [Fact]
    public async Task A_constant_cannot_inject_SQL_when_standard_conforming_strings_is_off()
    {
        await using var dataSource = NonConformingDataSource();
        await using (var connection = await dataSource.OpenConnectionAsync(Ct))
        await using (var show = new NpgsqlCommand("SHOW standard_conforming_strings", connection))
        {
            Assert.Equal("off", await show.ExecuteScalarAsync(Ct));
        }

        await using var db = new TypesValueDb(new MicroContextOptionsBuilder<TypesValueDb>().UseNpgsql(dataSource).Options);
        var payload = "\\'; DELETE FROM \"TypesVictims\"; --";

        var ids = await db.TypesValues.Where(Compare(nameof(TypesValue.Text), payload)).Select(v => v.Id).ToListAsync(Ct);
        var back = await db.TypesValues.Where(Compare(nameof(TypesValue.Text), "it's a \\ back")).Select(v => v.Id).ToListAsync(Ct);

        Assert.Equal(1L, await Fixture.ScalarAsync("SELECT count(*) FROM \"TypesVictims\"", Ct));
        Assert.Empty(ids);
        Assert.Equal([2], back);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("on")]
    public async Task Literals_keep_their_value_whatever_standard_conforming_strings_is(string setting)
    {
        var strings = NpgsqlTypeMappingSourceAccess.String;
        var bytes = NpgsqlTypeMappingSourceAccess.Bytes;
        await using var dataSource = setting == "off" ? NonConformingDataSource() : NpgsqlDataSource.Create(fixture.ConnectionString);
        await using var connection = await dataSource.OpenConnectionAsync(Ct);

        foreach (var value in new[] { "plain", "it's", "back\\slash", "\\'; SELECT 1; --", "\\\\x00" })
        {
            await using var command = new NpgsqlCommand($"SELECT {strings.GenerateSqlLiteral(value)}", connection);
            Assert.Equal(value, await command.ExecuteScalarAsync(Ct));
        }

        await using var bytea = new NpgsqlCommand($"SELECT {bytes.GenerateSqlLiteral(new byte[] { 0x5C, 0x27, 0x00, 0xFF })}", connection);
        Assert.Equal(new byte[] { 0x5C, 0x27, 0x00, 0xFF }, await bytea.ExecuteScalarAsync(Ct));
    }

    private static Expression<Func<TypesValue, bool>> Compare(string property, string value)
    {
        var row = Expression.Parameter(typeof(TypesValue), "v");
        return Expression.Lambda<Func<TypesValue, bool>>(Expression.Equal(Expression.Property(row, property), Expression.Constant(value)), row);
    }
}

[Collection(TypesSqlServerCollection.Name)]
public sealed class SqlServerConstantParameterTests(TypesSqlServerFixture fixture) : ConstantParameterTests(fixture);

#pragma warning disable EFMICRO001
internal static class NpgsqlTypeMappingSourceAccess
{
    public static Storage.TypeMapping String => PostgreSql.Storage.NpgsqlTypeMappingSource.Instance.FindMapping(typeof(string))!;

    public static Storage.TypeMapping Bytes => PostgreSql.Storage.NpgsqlTypeMappingSource.Instance.FindMapping(typeof(byte[]))!;
}
#pragma warning restore EFMICRO001
