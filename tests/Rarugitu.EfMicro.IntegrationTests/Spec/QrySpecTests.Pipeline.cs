using System.Text.RegularExpressions;
using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

// QRY-5 terminal operators, QRY-6 FindAsync, QRY-8 translation errors and client evaluation, QRY-9 parameters,
// QRY-10 plan cache, QRY-11 ToQueryString, QRY-12 TagWith.
public abstract partial class QrySpecTests
{
    private static readonly Regex ParameterMarker = new(@"[@:$][A-Za-z_0-9]+", RegexOptions.Compiled);

    private static bool IsInteresting(string name) => name.Length > 3 && name[0] == 'C';

    private static string Shout(string name) => name.ToUpperInvariant() + "!";

    private static string Describe(string customer, decimal total) => $"{customer}:{total:0.00}";

    // ------------------------------------------------------------------ QRY-5

    [Fact]
    [Trait("Requirement", "QRY-5")]
    public async Task ToArray_and_ToDictionary_async()
    {
        await using var db = Fixture.Shop();

        var array = await db.Carriers.OrderBy(s => s.Id).Select(s => s.Name).ToArrayAsync(Ct);
        var byId = await db.Customers.ToDictionaryAsync(c => c.Id, Ct);
        var names = await db.Customers.ToDictionaryAsync(c => c.Id, c => c.Name, Ct);

        AssertSeq(["FastShip", "SlowBoat", "Unused"], array);
        Assert.Equal(5, byId.Count);
        Assert.Equal("Dave", byId[4].Name);
        Assert.Equal("Eve", names[5]);
    }

    [Fact]
    [Trait("Requirement", "QRY-5")]
    public async Task Synchronous_enumeration_and_operators_work()
    {
        await using var db = Fixture.Shop();

        var list = db.Orders.Where(o => o.CustomerId == 1).OrderBy(o => o.Id).ToList();
        var seen = new List<int>();
        foreach (var order in db.Orders.Where(o => o.CustomerId == 3))
        {
            seen.Add(order.Id);
        }

        AssertSeq([1, 2, 3], list.Select(o => o.Id));
        AssertSeq([5, 6], Sorted(seen));
        Assert.Equal(3, db.Orders.Count(o => o.CustomerId == 1));
        Assert.Equal("Bob", db.Customers.Where(c => c.Id == 2).Select(c => c.Name).Single());
        Assert.Equal(250.00m, db.Orders.Max(o => o.Total));
        await Task.CompletedTask;
    }

    [Fact]
    [Trait("Requirement", "QRY-5")]
    public async Task Streaming_with_AsAsyncEnumerable_and_ForEachAsync()
    {
        await using var db = Fixture.Shop();
        var streamed = new List<string>();
        var forEach = new List<string>();

        await foreach (var name in db.Customers.OrderBy(c => c.Id).Select(c => c.Name).AsAsyncEnumerable().WithCancellation(Ct))
        {
            streamed.Add(name);
        }

        await db.Customers.OrderBy(c => c.Id).Select(c => c.Name).ForEachAsync(forEach.Add, Ct);

        AssertSeq(["Alice", "Bob", "Carol", "Dave", "Eve"], streamed);
        Assert.Equal(streamed, forEach);
    }

    [Fact]
    [Trait("Requirement", "QRY-5")]
    public async Task A_cancelled_token_cancels_the_query()
    {
        await using var db = Fixture.Shop();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.Orders.ToListAsync(cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.Orders.CountAsync(cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.Orders.FirstOrDefaultAsync(cancelled.Token));
    }

    // ------------------------------------------------------------------ QRY-6

    [Fact]
    [Trait("Requirement", "QRY-6")]
    public async Task FindAsync_by_key_composite_key_and_missing_key()
    {
        await using var db = Fixture.Shop();

        var carol = await db.Customers.FindAsync([3], Ct);
        var tag = await db.ProductTags.FindAsync([2, 2], Ct);
        var missingTag = await db.ProductTags.FindAsync([4, 4], Ct);
        var missing = await db.Customers.FindAsync([404], Ct);
#pragma warning disable xUnit1051 // FindAsync(key, token) binds to the params overload, as in EF Core.
        var paramsForm = await db.Customers.FindAsync(5, Ct);
#pragma warning restore xUnit1051

        Assert.Equal("Carol", carol?.Name);
        Assert.Equal(new Address("3 Rynek", "Kraków", "PL"), carol?.Address);
        Assert.NotNull(tag);
        Assert.Null(missingTag);
        Assert.Null(missing);
        Assert.Equal("Eve", paramsForm?.Name);
    }

    [Fact]
    [Trait("Requirement", "QRY-6")]
    public async Task FindAsync_rejects_a_wrong_number_or_type_of_key_values()
    {
        await using var db = Fixture.Shop();

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await db.Customers.FindAsync([1, 2], Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await db.ProductTags.FindAsync([1], Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await db.Customers.FindAsync(["1"], Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-6")]
    public async Task FindAsync_always_queries_the_database_and_returns_fresh_instances()
    {
        var (factory, logs) = CaptureLogs();
        using var _ = factory;
        await using var write = Fixture.Write(o => o.UseLoggerFactory(factory));
        var row = new PlainRow { Name = Unique("find"), Counter = 1 };
        await write.PlainRows.InsertAsync(row, Ct);

        var first = await write.PlainRows.FindAsync([row.Id], Ct);
        await Fixture.ExecuteAsync($"UPDATE {Fixture.Q("PlainRows")} SET {Fixture.Q("Counter")} = 2 WHERE {Fixture.Q("Id")} = {row.Id}", Ct);

        var second = await write.PlainRows.FindAsync([row.Id], Ct);

        Assert.Equal(1, first?.Counter);
        Assert.Equal(2, second?.Counter);
        Assert.NotSame(first, second);
        Assert.True(LoggedStatements(logs).Length >= 1);
        Assert.True(logs.Messages.Count(m => m.Message.Contains("SELECT", StringComparison.Ordinal) && m.Message.Contains("PlainRows", StringComparison.Ordinal)) >= 2);
    }

    // ------------------------------------------------------------------ QRY-8

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public async Task Untranslatable_where_throws_naming_the_failing_expression()
    {
        await using var db = Fixture.Shop();

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Customers.Where(c => IsInteresting(c.Name)).ToListAsync(Ct));

        Assert.Contains("IsInteresting", error.Message);
        Assert.True(error.Message.Length > 60, "The message should explain the reason and give a hint, not just name the expression.");
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public async Task Untranslatable_ordering_and_aggregates_throw()
    {
        await using var db = Fixture.Shop();

        var orderBy = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Customers.OrderBy(c => Shout(c.Name)).ToListAsync(Ct));
        var count = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Customers.CountAsync(c => IsInteresting(c.Name), Ct));
        var sync = Assert.ThrowsAny<InvalidOperationException>(() => db.Customers.Where(c => c.Name.GetHashCode() == 42).ToList());

        Assert.Contains("Shout", orderBy.Message);
        Assert.Contains("IsInteresting", count.Message);
        Assert.Contains("GetHashCode", sync.Message);
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public async Task Client_evaluation_in_the_final_projection_must_be_allowed()
    {
        await using var db = Fixture.Shop();

#pragma warning disable EFM1012 // the build would reject this query; here the run time does
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Customers.Select(c => Shout(c.Name)).ToListAsync(Ct));
#pragma warning restore EFM1012
        var labels = await db.Customers.AllowClientEvaluation().OrderBy(c => c.Id).Select(c => new { c.Id, Label = Shout(c.Name) }).ToListAsync(Ct);
        var described = await db.Orders.Where(o => o.Id == 6).Select(o => Describe(o.Customer.Name, o.Total)).AllowClientEvaluation().SingleAsync(Ct);

        Assert.Contains("Shout", error.Message);
        Assert.Contains("AllowClientEvaluation()", error.Message);
        AssertSeq(["ALICE!", "BOB!", "CAROL!", "DAVE!", "EVE!"], labels.Select(l => l.Label));
        Assert.Equal("Carol:250.00", described);
    }

    [Fact]
    [Trait("Requirement", "QRY-8")]
    public async Task Client_evaluated_projection_followed_by_a_filter_throws()
    {
        await using var db = Fixture.Shop();

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Customers
            .AllowClientEvaluation()
            .Select(c => new { c.Id, Label = Shout(c.Name) })
            .Where(x => x.Label == "BOB!")
            .ToListAsync(Ct));

        Assert.Contains("Shout", error.Message);
    }

    // ------------------------------------------------------------------ QRY-9 / QRY-11

    [Fact]
    [Trait("Requirement", "QRY-9")]
    [Trait("Requirement", "QRY-11")]
    public async Task Captured_variables_become_parameters_and_literals_stay_constants()
    {
        await using var db = Fixture.Shop();
        var secret = "Zebra-Secret-7731";

        var parameterized = db.Customers.Where(c => c.Name == secret).ToQueryString();
        var stringLiteral = db.Customers.Where(c => c.Name == "Alice").ToQueryString();
        var numberLiteral = db.Customers.Where(c => c.Id == 4242).ToQueryString();

        Assert.Contains("SELECT", parameterized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Customers", parameterized);
        Assert.DoesNotContain(secret, SqlBody(parameterized));
        Assert.Matches(ParameterMarker, SqlBody(parameterized));

        // S-5: string (and other user-data) constants are sent as parameters too; numbers stay literals.
        Assert.DoesNotContain("Alice", SqlBody(stringLiteral));
        Assert.Matches(ParameterMarker, SqlBody(stringLiteral));
        Assert.Contains("4242", SqlBody(numberLiteral));
        Assert.DoesNotMatch(ParameterMarker, SqlBody(numberLiteral));
        Assert.Empty(await db.Customers.Where(c => c.Name == secret).ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-9")]
    [Trait("Requirement", "QRY-11")]
    public async Task Contains_values_are_not_inlined_into_the_sql()
    {
        await using var db = Fixture.Shop();
        List<int> ids = [987654, 876543];

        var sql = db.Orders.Where(o => ids.Contains(o.Id)).ToQueryString();

        Assert.DoesNotContain("987654", SqlBody(sql));
        Assert.DoesNotContain("876543", SqlBody(sql));
    }

    [Fact]
    [Trait("Requirement", "QRY-11")]
    public async Task ToQueryString_shows_the_sql_without_running_it()
    {
        await using var db = Fixture.Shop();

        var sql = db.Orders.Where(o => o.Total > 100m).OrderBy(o => o.Id).Include(o => o.Lines).Take(5).ToQueryString();

        Assert.Contains("SELECT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Orders", sql);
        Assert.Contains("OrderLines", sql);
        Assert.Contains("Total", sql);
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ QRY-10

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public async Task Repeated_query_shape_with_different_captured_values_returns_correct_results()
    {
        await using var db = Fixture.Shop();
        decimal[] expected = [30.00m, 120.00m, 15.50m, 200.00m, 99.99m, 250.00m, 45.25m];

        for (var round = 0; round < 2; round++)
        {
            for (var id = 1; id <= 7; id++)
            {
                Assert.Equal(expected[id - 1], await db.Orders.Where(o => o.Id == id).Select(o => o.Total).SingleAsync(Ct));
            }
        }
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    public async Task Queries_that_differ_only_in_literals_do_not_share_a_plan()
    {
        await using var db = Fixture.Shop();

        Assert.Equal(1, (await db.Customers.FirstAsync(c => c.Name == "Alice", Ct)).Id);
        Assert.Equal(2, (await db.Customers.FirstAsync(c => c.Name == "Bob", Ct)).Id);
        Assert.Single(await db.Orders.OrderBy(o => o.Id).Take(1).ToListAsync(Ct));
        Assert.Equal(3, (await db.Orders.OrderBy(o => o.Id).Take(3).ToListAsync(Ct)).Count);
        Assert.Equal(4, (await db.Orders.OrderBy(o => o.Id).Skip(3).FirstAsync(Ct)).Id);
        Assert.Equal(6, (await db.Orders.OrderBy(o => o.Id).Skip(5).FirstAsync(Ct)).Id);
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    [Trait("Requirement", "QRY-7")]
    public async Task Same_shape_with_null_and_non_null_parameter_values()
    {
        await using var db = Fixture.Shop();
        int?[] ratings = [5, null, 3, null, 5];
        int[][] expected = [[1], [2, 5], [3, 4], [2, 5], [1]];

        for (var i = 0; i < ratings.Length; i++)
        {
            var rating = ratings[i];
            Assert.Equal(expected[i], Sorted((await db.Customers.Where(c => c.Rating == rating).ToListAsync(Ct)).Select(c => c.Id)));
        }
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    [Trait("Requirement", "QRY-9")]
    public async Task Same_shape_with_different_list_sizes_and_wildcard_parameters()
    {
        await using var db = Fixture.Shop();

        for (var size = 0; size <= 8; size++)
        {
            var ids = Enumerable.Range(1, size).ToList();
            Assert.Equal(Math.Min(size, 7), await db.Orders.CountAsync(o => ids.Contains(o.Id), Ct));
        }

        foreach (var (prefix, expected) in new[] { ("a%", new[] { 3 }), ("ab", new[] { 1, 11 }), ("a_", new[] { 4 }), ("a", new[] { 1, 3, 4, 5, 11 }) })
        {
            Assert.Equal(expected, Sorted((await db.TextRows.Where(t => t.Value!.StartsWith(prefix)).ToListAsync(Ct)).Select(t => t.Id)));
        }
    }

    [Fact]
    [Trait("Requirement", "QRY-10")]
    [Trait("Requirement", "CTX-4")]
    public async Task Many_concurrent_executions_of_one_shape_each_get_their_own_values()
    {
        await using var db = Fixture.Shop();
        decimal[] totals = [30.00m, 120.00m, 15.50m, 200.00m, 99.99m, 250.00m, 45.25m];

        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(async i =>
        {
            var id = (i % 7) + 1;
            var total = await db.Orders.Where(o => o.Id == id).Select(o => o.Total).SingleAsync(Ct);
            return (id, total);
        }));

        Assert.All(results, r => Assert.Equal(totals[r.id - 1], r.total));
    }

    // ------------------------------------------------------------------ QRY-12

    [Fact]
    [Trait("Requirement", "QRY-12")]
    public async Task TagWith_adds_a_sql_comment()
    {
        await using var db = Fixture.Shop();

        var sql = db.Orders.TagWith("spec-tag-42").Where(o => o.Id == 1).ToQueryString();

        var tagLine = Assert.Single(sql.Split('\n'), l => l.Contains("spec-tag-42", StringComparison.Ordinal));
        Assert.True(tagLine.TrimStart().StartsWith("--", StringComparison.Ordinal) || tagLine.Contains("/*", StringComparison.Ordinal), tagLine);
        Assert.Single(await db.Orders.TagWith("spec-tag-42").Where(o => o.Id == 1).ToListAsync(Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-12")]
    public async Task Multiline_and_hostile_tags_cannot_break_the_statement()
    {
        var (factory, logs) = CaptureLogs();
        using var _ = factory;
        await using var db = Fixture.Shop(o => o.UseLoggerFactory(factory));

        var count = await db.Orders
            .TagWith("first line\nsecond line")
            .TagWith("it's */ DROP TABLE x; -- tricky")
            .CountAsync(o => o.CustomerId == 1, Ct);

        Assert.Equal(3, count);
        Assert.Contains(logs.Messages, m => m.Message.Contains("second line", StringComparison.Ordinal));
        Assert.Equal(7, await db.Orders.CountAsync(Ct));
    }
}
