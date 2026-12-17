using System.Linq.Expressions;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Types;

/// <summary>
/// D-23: a <see cref="DateTime"/> sent to PostgreSQL's <c>timestamp with time zone</c> must be UTC (or Local, sent as the
/// same instant in UTC). Kind=Unspecified throws EF Micro's own message on every path; before, list Contains, writes and
/// scalar parameters failed with a raw Npgsql InvalidCastException, and Local values in lists failed too.
/// </summary>
[Collection(TypesPostgreSqlCollection.Name)]
public sealed class PostgreSqlDateTimeKindTests(TypesPostgreSqlFixture fixture)
{
    private static readonly DateTime Second = new(2026, 7, 2, 23, 30, 5, DateTimeKind.Utc);
    private static readonly DateTime Unspecified = DateTime.SpecifyKind(Second, DateTimeKind.Unspecified);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TypesEventDb Db() => new(fixture.Options<TypesEventDb>());

    private static void AssertKindError(InvalidOperationException error)
    {
        Assert.StartsWith("EF Micro:", error.Message);
        Assert.Contains("Kind=Unspecified", error.Message);
        Assert.Contains("timestamp with time zone", error.Message);
    }

    [Fact]
    public async Task Utc_and_Local_values_match_the_same_instant()
    {
        await using var db = Db();
        var local = Second.ToLocalTime();

        var byUtc = await db.TypesEvents.Where(e => e.At == Second).Select(e => e.Id).ToListAsync(Ct);
        var byLocal = await db.TypesEvents.Where(e => e.At == local).Select(e => e.Id).ToListAsync(Ct);
        var localList = new List<DateTime> { local, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Local) };
        var byLocalList = await db.TypesEvents.Where(e => localList.Contains(e.At)).Select(e => e.Id).ToListAsync(Ct);
        var read = await db.TypesEvents.Where(e => e.Id == 2).Select(e => e.At).SingleAsync(Ct);

        Assert.Equal([2], byUtc);
        Assert.Equal([2], byLocal);
        Assert.Equal([2], byLocalList);
        Assert.Equal(DateTimeKind.Utc, read.Kind);
        Assert.Equal(Second, read);
    }

    [Fact]
    public async Task Unspecified_scalar_parameter_throws_EF_Micro_message()
    {
        await using var db = Db();
        var value = Unspecified;
        DateTime? nullable = Unspecified;

        AssertKindError(await Assert.ThrowsAsync<InvalidOperationException>(() => db.TypesEvents.Where(e => e.At == value).ToListAsync(Ct)));
        AssertKindError(await Assert.ThrowsAsync<InvalidOperationException>(() => db.TypesEvents.Where(e => e.AtOrNull == nullable).ToListAsync(Ct)));
        AssertKindError(Assert.Throws<InvalidOperationException>(() => db.TypesEvents.Where(e => e.At == value).ToQueryString()));
    }

    [Fact]
    public async Task Unspecified_value_in_a_list_Contains_throws_EF_Micro_message()
    {
        await using var db = Db();
        var values = new[] { Second, Unspecified };

        AssertKindError(await Assert.ThrowsAsync<InvalidOperationException>(() => db.TypesEvents.Where(e => values.Contains(e.At)).ToListAsync(Ct)));
        AssertKindError(Assert.Throws<InvalidOperationException>(() => db.TypesEvents.Where(e => values.Contains(e.At)).ToQueryString()));
    }

    [Fact]
    public async Task Unspecified_constant_throws_EF_Micro_message()
    {
        await using var db = Db();
        var e = Expression.Parameter(typeof(TypesEvent), "e");
        var predicate = Expression.Lambda<Func<TypesEvent, bool>>(Expression.Equal(Expression.Property(e, nameof(TypesEvent.At)), Expression.Constant(Unspecified)), e);

        AssertKindError(await Assert.ThrowsAsync<InvalidOperationException>(() => db.TypesEvents.Where(predicate).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Unspecified_value_in_writes_throws_EF_Micro_message_and_writes_nothing()
    {
        await using var db = Db();
        var value = Unspecified;

        AssertKindError(await Assert.ThrowsAsync<InvalidOperationException>(() => db.TypesEvents.InsertAsync(new TypesEvent { Id = 100, At = Unspecified }, Ct)));
        AssertKindError(await Assert.ThrowsAsync<InvalidOperationException>(() => db.TypesEvents.UpdateAsync(new TypesEvent { Id = 1, At = Unspecified }, Ct)));
        AssertKindError(await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.TypesEvents.Where(x => x.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(x => x.AtOrNull, value), Ct)));

        Assert.Equal(0, await db.TypesEvents.CountAsync(x => x.Id == 100, Ct));
        Assert.Null(await db.TypesEvents.Where(x => x.Id == 1).Select(x => x.AtOrNull).SingleAsync(Ct));
    }
}
