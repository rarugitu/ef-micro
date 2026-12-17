using System.Linq.Expressions;
using Rarugitu.EfMicro.Query;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Infra;

/// <summary>
/// S-5, A-2: dynamically built predicates (<c>Expression.Constant(dateTime)</c>, as OData, dynamic LINQ and predicate
/// builders produce) with the same ticks but another <see cref="DateTimeKind"/> get their own plan. They used to reuse the
/// plan of the first Kind executed: after a UTC value an Unspecified one was not refused on PostgreSQL (D-23), after an
/// Unspecified one a UTC one was refused, and after a Local one a UTC one was sent as the Local instant (wrong rows when
/// the machine's time zone is not UTC).
/// </summary>
public abstract class InfraConstantKeyTests(InfraFixture fixture)
{
    private static readonly DateTime At = new(2026, 3, 1, 5, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary><c>s =&gt; s.At &gt;= value</c> with the value as a constant node.</summary>
    private static Expression<Func<InfraStamp, bool>> AtLeast(DateTime value)
    {
        var s = Expression.Parameter(typeof(InfraStamp), "s");
        return Expression.Lambda<Func<InfraStamp, bool>>(Expression.GreaterThanOrEqual(Expression.Property(s, nameof(InfraStamp.At)), Expression.Constant(value)), s);
    }

    /// <summary>
    /// The ids the database returns for <paramref name="value"/>, or <see langword="null"/> when the value is refused:
    /// PostgreSQL's <c>timestamptz</c> compares instants (a Local value is converted to UTC, an Unspecified one is refused,
    /// D-23); SQL Server's <c>datetime2</c> compares the wall-clock value whatever the Kind. Computed from the machine's time
    /// zone, so the test holds in any.
    /// </summary>
    private List<int>? Expected(DateTime value)
    {
        long? ticks = fixture.IsSqlServer
            ? value.Ticks
            : value.Kind switch
            {
                DateTimeKind.Utc => value.Ticks,
                DateTimeKind.Local => value.ToUniversalTime().Ticks,
                _ => null,
            };
        return ticks is null ? null : [.. InfraSeed.Stamps.Where(s => s.At.Ticks >= ticks).Select(s => s.Id).Order()];
    }

    private static async Task<List<int>?> Actual(InfraStampDb db, DateTime value, bool refusable)
    {
        try
        {
            return await db.InfraStamps.Where(AtLeast(value)).OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(Ct);
        }
        catch (InvalidOperationException e) when (refusable && e.Message.Contains("Kind=Unspecified", StringComparison.Ordinal))
        {
            return null;
        }
    }

    public static TheoryData<DateTimeKind, DateTimeKind> Orders => new()
    {
        { DateTimeKind.Utc, DateTimeKind.Unspecified },
        { DateTimeKind.Unspecified, DateTimeKind.Utc },
        { DateTimeKind.Local, DateTimeKind.Utc },
        { DateTimeKind.Utc, DateTimeKind.Local },
        { DateTimeKind.Local, DateTimeKind.Unspecified },
    };

    [Theory]
    [MemberData(nameof(Orders))]
    public async Task A_DateTime_constant_with_the_same_ticks_and_another_kind_gets_its_own_plan(DateTimeKind first, DateTimeKind second)
    {
        await using var db = new InfraStampDb(fixture.Options<InfraStampDb>());
        ((QueryPipeline)db.Services.QueryPipeline).CreateCaches(100); // fresh caches: the first kind compiles the plan

        foreach (var kind in new[] { first, second, first })
        {
            var value = DateTime.SpecifyKind(At, kind);
            Assert.Equal(Expected(value), await Actual(db, value, refusable: !fixture.IsSqlServer));
        }
    }
}

[Collection(PostgreSqlInfraCollection.Name)]
public sealed class PostgreSqlInfraConstantKeyTests(PostgreSqlInfraFixture fixture) : InfraConstantKeyTests(fixture);

[Collection(SqlServerInfraCollection.Name)]
public sealed class SqlServerInfraConstantKeyTests(SqlServerInfraFixture fixture) : InfraConstantKeyTests(fixture);
