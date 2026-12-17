using System.Linq.Expressions;
using Rarugitu.EfMicro.Query;
using Rarugitu.EfMicro.Tests.Queries;

namespace Rarugitu.EfMicro.Tests.Fixes.Infra;

// Own context types, so the cache states these tests rely on are not shared with other tests.
public sealed class InfraConstantKeyContext(MicroContextOptions options) : LibraryContext(options);

public sealed class InfraConstantKeySqlServerContext(MicroContextOptions options) : LibraryContext(options);

/// <summary>
/// S-5, A-2: the plan cache and the shape cache tell constants apart the way S-5's constant parameters do: a
/// <see cref="DateTime"/>'s Kind, a <see cref="DateTimeOffset"/>'s offset and a <see langword="decimal"/>'s scale. Equal
/// by <see cref="object.Equals(object)"/>, such constants still send different data, so a query built with one must not
/// reuse the plan of the other (dynamically built predicates put values into the tree as constants).
/// </summary>
public sealed class InfraConstantKeyTests
{
    private static readonly DateTime Instant = new(2026, 3, 1, 5, 0, 0, DateTimeKind.Utc);

    /// <summary>Pairs of constants that are equal by <see cref="object.Equals(object)"/> but send different data.</summary>
    public static TheoryData<object, object> DifferentData => new()
    {
        { Instant, DateTime.SpecifyKind(Instant, DateTimeKind.Unspecified) },
        { Instant, DateTime.SpecifyKind(Instant, DateTimeKind.Local) },
        { DateTime.SpecifyKind(Instant, DateTimeKind.Local), DateTime.SpecifyKind(Instant, DateTimeKind.Unspecified) },
        { new DateTimeOffset(Instant), new DateTimeOffset(Instant).ToOffset(TimeSpan.FromHours(2)) },
        { 1.0m, 1.00m },
        { 0m, 0.000m },
    };

    private static Expression Equal<T>(string property, object value)
    {
        var b = Expression.Parameter(typeof(T), "b");
        return Expression.Lambda(Expression.Equal(Expression.Property(b, property), Expression.Constant(value)), b);
    }

    private static Expression<Func<Book, bool>> PublishedAt(DateTime value) => (Expression<Func<Book, bool>>)Equal<Book>(nameof(Book.PublishedAt), value);

    private static Expression<Func<Book, bool>> Price(decimal value) => (Expression<Func<Book, bool>>)Equal<Book>(nameof(Book.Price), value);

    private static Expression<Func<Event, bool>> Starts(DateTimeOffset value) => (Expression<Func<Event, bool>>)Equal<Event>(nameof(Event.Starts), value);

    [Theory]
    [MemberData(nameof(DifferentData))]
    public void The_plan_cache_key_tells_the_constants_apart(object a, object b)
    {
        Assert.True(a.Equals(b)); // what the comparer used to rely on

        var comparer = ExpressionEqualityComparer.Instance;
        Expression[] Shapes(object value) =>
        [
            Expression.Constant(value),
            Expression.Convert(Expression.Constant(value), typeof(object)),
            Expression.NewArrayInit(value.GetType(), Expression.Constant(value)),
        ];

        var left = Shapes(a);
        var right = Shapes(b);
        var same = Shapes(System.Runtime.CompilerServices.RuntimeHelpers.GetObjectValue(a)!); // another box, same data
        for (var i = 0; i < left.Length; i++)
        {
            Assert.False(comparer.Equals(left[i], right[i]));
            Assert.NotEqual(comparer.GetHashCode(left[i]), comparer.GetHashCode(right[i]));
            Assert.True(comparer.Equals(left[i], same[i]));
            Assert.Equal(comparer.GetHashCode(left[i]), comparer.GetHashCode(same[i]));
        }
    }

    /// <summary>The declaration of a UTC instant in PostgreSQL's <c>ToQueryString</c> output.</summary>
    private static string Declared(DateTime utc) => $"-- @__0='{utc:yyyy-MM-ddTHH:mm:ss}Z'";

    [Fact]
    public void A_DateTime_constant_of_another_kind_does_not_reuse_the_plan()
    {
        using var db = new InfraConstantKeyContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);
        db.UseShapeCache();
        string Sql(DateTime value) => db.Books.Where(PublishedAt(value)).Select(b => b.Id).ToQueryString();
        var utc = Instant.AddDays(1);
        var unspecified = DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);
        var local = DateTime.SpecifyKind(utc, DateTimeKind.Local);
        var utcSql = Sql(utc);

        // UTC first: a later Unspecified value with the same ticks is refused (D-23), not sent as the cached UTC value.
        Assert.Contains("-- @__0='2026-03-02T05:00:00Z'", utcSql);
        Assert.Throws<InvalidOperationException>(() => Sql(unspecified));

        // A Local value is sent as its own instant in UTC (here: whatever the machine's time zone is).
        Assert.Contains(Declared(local.ToUniversalTime()), Sql(local));
        Assert.Equal(utcSql, Sql(utc));

        // Unspecified first: a later UTC value with the same ticks is accepted.
        var later = Instant.AddDays(2);
        Assert.Throws<InvalidOperationException>(() => Sql(DateTime.SpecifyKind(later, DateTimeKind.Unspecified)));
        Assert.Contains("-- @__0='2026-03-03T05:00:00Z'", Sql(later));

        // Local first: a later UTC value with the same ticks is sent as UTC, not as the cached Local instant.
        var third = Instant.AddDays(3);
        var thirdLocal = DateTime.SpecifyKind(third, DateTimeKind.Local);
        Assert.Contains(Declared(thirdLocal.ToUniversalTime()), Sql(thirdLocal));
        Assert.Contains("-- @__0='2026-03-04T05:00:00Z'", Sql(third));
    }

    [Fact]
    public void A_decimal_constant_of_another_scale_or_a_DateTimeOffset_of_another_offset_does_not_reuse_the_plan()
    {
        // PostgreSQL's declarations show the decimal as sent (SQL Server's format it), SQL Server's keep the offset.
        using var pg = new InfraConstantKeyContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);
        using var sqlServer = new InfraConstantKeySqlServerContext(new MicroContextOptionsBuilder().UseSqlServer("Server=unused").Options);
        pg.UseShapeCache();
        sqlServer.UseShapeCache();
        string PriceSql(decimal value) => pg.Books.Where(Price(value)).Select(b => b.Id).ToQueryString();
        string StartsSql(DateTimeOffset value) => sqlServer.Events.Where(Starts(value)).Select(e => e.Id).ToQueryString();

        Assert.Contains("-- @__0='1.0'\n", PriceSql(1.0m));
        Assert.Contains("-- @__0='1.00'\n", PriceSql(1.00m));
        Assert.Contains("-- @__0='1.0'\n", PriceSql(1.0m));

        var utc = new DateTimeOffset(Instant);
        Assert.Contains("DECLARE @__0 datetimeoffset = '2026-03-01T05:00:00.0000000+00:00';", StartsSql(utc));
        Assert.Contains("DECLARE @__0 datetimeoffset = '2026-03-01T07:00:00.0000000+02:00';", StartsSql(utc.ToOffset(TimeSpan.FromHours(2))));
        Assert.Contains("DECLARE @__0 datetimeoffset = '2026-03-01T05:00:00.0000000+00:00';", StartsSql(utc));
    }

    [Fact]
    public void Constants_with_the_same_data_still_share_one_plan()
    {
        using var db = new InfraConstantKeyContext(new MicroContextOptionsBuilder().UseNpgsql("Host=unused").Options);
        db.UseShapeCache();
        var day = Instant.AddDays(10);
        _ = db.Books.Where(PublishedAt(day)).Select(b => b.Id).ToQueryString();
        _ = db.Books.Where(Price(2.50m)).Select(b => b.Id).ToQueryString();
        var compiled = db.PlanCount();

        _ = db.Books.Where(PublishedAt(new DateTime(day.Ticks, DateTimeKind.Utc))).Select(b => b.Id).ToQueryString();
        _ = db.Books.Where(Price(decimal.Parse("2.50", System.Globalization.CultureInfo.InvariantCulture))).Select(b => b.Id).ToQueryString();

        Assert.Equal(compiled, db.PlanCount());
    }
}
