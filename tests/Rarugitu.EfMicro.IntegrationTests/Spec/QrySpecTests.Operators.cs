using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

/// <summary>QRY: querying. Seeded shop data (ids in SpecSchema): customers 1..5, orders 1..7, lines 1..8, products 1..5.</summary>
public abstract partial class QrySpecTests(SpecFixture fixture) : SpecTestBase(fixture)
{
    private const decimal AllOrdersTotal = 760.74m;

    // ------------------------------------------------------------------ QRY-1

    [Fact]
    [Trait("Requirement", "QRY-1")]
    public async Task MicroSet_is_a_queryable_whose_queries_run_as_one_statement()
    {
        var (factory, logs) = CaptureLogs();
        using var _ = factory;
        await using var db = Fixture.Shop(o => o.UseLoggerFactory(factory));

        Assert.IsAssignableFrom<IQueryable<Order>>(db.Orders);
        var orders = await db.Orders
            .Where(o => o.Customer.Address.Country == "NO" && o.Total > 20m)
            .OrderByDescending(o => o.Id)
            .Take(2)
            .ToListAsync(Ct);

        AssertSeq([7, 4], orders.Select(o => o.Id));
        Assert.Single(LoggedStatements(logs));
    }

    [Fact]
    [Trait("Requirement", "QRY-1")]
    [Trait("Requirement", "QRY-5")]
    public async Task Await_foreach_works_directly_on_a_set_and_on_a_composed_query()
    {
        await using var db = Fixture.Shop();
        var fromSet = new List<int>();
        var fromQuery = new List<int>();

        await using (var enumerator = db.Carriers.GetAsyncEnumerator(Ct))
        {
            while (await enumerator.MoveNextAsync())
            {
                fromSet.Add(enumerator.Current.Id);
            }
        }

        await foreach (var order in db.Orders.Where(o => o.CustomerId == 1).AsAsyncEnumerable().WithCancellation(Ct))
        {
            fromQuery.Add(order.Id);
        }

        AssertSeq([1, 2, 3], Sorted(fromSet));
        AssertSeq([1, 2, 3], Sorted(fromQuery));
    }

    // ------------------------------------------------------------------ QRY-2: Where / Select

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Where_with_and_or_not()
    {
        await using var db = Fixture.Shop();

        var ids = await db.Orders
            .Where(o => (o.Status == OrderStatus.Paid || o.Status == OrderStatus.Pending) && !(o.Total > 100m))
            .Select(o => o.Id)
            .ToListAsync(Ct);

        AssertSeq([1, 3, 7], Sorted(ids));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Chained_where_calls_combine()
    {
        await using var db = Fixture.Shop();
        IQueryable<Order> query = db.Orders;
        query = query.Where(o => o.CustomerId == 1);
        query = query.Where(o => o.Total < 100m);

        AssertSeq([1, 3], Sorted((await query.ToListAsync(Ct)).Select(o => o.Id)));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Select_scalar_anonymous_record_and_member_init()
    {
        await using var db = Fixture.Shop();

        var names = await db.Customers.OrderBy(c => c.Id).Select(c => c.Name).ToListAsync(Ct);
        var anonymous = await db.Orders.Where(o => o.Id == 4).Select(o => new { o.Id, o.Total, Customer = o.Customer.Name }).SingleAsync(Ct);
        var record = await db.Orders.Where(o => o.Id == 6).Select(o => new OrderSummary(o.Id, o.Customer.Name, o.Total)).SingleAsync(Ct);
        var dto = await db.Orders.Where(o => o.Id == 2).Select(o => new OrderDto { Id = o.Id, Status = o.Status, CustomerName = o.Customer.Name }).SingleAsync(Ct);

        AssertSeq(["Alice", "Bob", "Carol", "Dave", "Eve"], names);
        Assert.Equal((4, 200.00m, "Bob"), (anonymous.Id, anonymous.Total, anonymous.Customer));
        Assert.Equal(new OrderSummary(6, "Carol", 250.00m), record);
        Assert.Equal((2, OrderStatus.Shipped, "Alice"), (dto.Id, dto.Status, dto.CustomerName));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Select_entity_materializes_every_mapped_member()
    {
        await using var db = Fixture.Shop();

        var carol = await db.Customers.SingleAsync(c => c.Id == 3, Ct);

        Assert.Equal("Carol", carol.Name);
        Assert.Equal("carol@example.com", carol.Email);
        Assert.Equal(3, carol.Rating);
        Assert.Equal(CustomerTier.Gold, carol.Tier);
        Assert.Equal(Perks.FreeShipping | Perks.Priority, carol.Perks);
        Assert.Equal(new Address("3 Rynek", "Kraków", "PL"), carol.Address);
        Assert.Equal(new DateTimeOffset(2026, 2, 1, 7, 0, 0, TimeSpan.Zero), carol.SignedUpAt);
        Assert.Empty(carol.Orders);
        Assert.Null(carol.Profile);
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Conditional_and_coalesce_follow_csharp_semantics()
    {
        await using var db = Fixture.Shop();

        var rows = await db.Customers
            .OrderBy(c => c.Id)
            .Select(c => new { c.Name, Contact = c.Email ?? "n/a", Level = c.Rating > 3 ? "high" : "low" })
            .ToListAsync(Ct);
        var atLeastThree = (await db.Customers.Where(c => (c.Rating ?? 0) >= 3).ToListAsync(Ct)).Select(c => c.Id);

        Assert.Equal(
            [("Alice", "alice@example.com", "high"), ("Bob", "n/a", "low"), ("Carol", "carol@example.com", "low"), ("Dave", "n/a", "low"), ("Eve", "eve@example.com", "low")],
            rows.Select(r => (r.Name, r.Contact, r.Level)));
        AssertSeq([1, 3, 4], Sorted(atLeastThree));
    }

    // ------------------------------------------------------------------ QRY-2: ordering and paging

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task OrderBy_ThenBy_and_descending_forms()
    {
        await using var db = Fixture.Shop();

        var ids = (await db.Orders.OrderBy(o => o.CustomerId).ThenByDescending(o => o.Total).ToListAsync(Ct)).Select(o => o.Id);
        var byDesc = (await db.Orders.OrderByDescending(o => o.CustomerId).ThenBy(o => o.PlacedOn).ToListAsync(Ct)).Select(o => o.Id);

        AssertSeq([2, 1, 3, 4, 6, 5, 7], ids);
        AssertSeq([7, 5, 6, 4, 1, 2, 3], byDesc);
    }

    [Theory]
    [Trait("Requirement", "QRY-2")]
    [InlineData(0, 3, new[] { 1, 2, 3 })]
    [InlineData(3, 3, new[] { 4, 5, 6 })]
    [InlineData(6, 3, new[] { 7 })]
    [InlineData(7, 3, new int[0])]
    [InlineData(100, 5, new int[0])]
    [InlineData(2, 0, new int[0])]
    public async Task Skip_and_take_page_through_results(int skip, int take, int[] expected)
    {
        await using var db = Fixture.Shop();

        var ids = (await db.Orders.OrderBy(o => o.Id).Skip(skip).Take(take).ToListAsync(Ct)).Select(o => o.Id);

        Assert.Equal(expected, ids);
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Take_zero_and_skip_beyond_end_are_empty()
    {
        await using var db = Fixture.Shop();

        Assert.Empty(await db.Orders.Take(0).ToListAsync(Ct));
        Assert.Empty(await db.Orders.OrderBy(o => o.Id).Skip(1000).ToListAsync(Ct));
        Assert.Equal(0, await db.Orders.Take(0).CountAsync(Ct));
        Assert.Equal(2, await db.Orders.OrderBy(o => o.Id).Skip(5).CountAsync(Ct));
    }

    // ------------------------------------------------------------------ QRY-2: element operators

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-5")]
    public async Task First_on_empty_throws_and_FirstOrDefault_returns_null()
    {
        await using var db = Fixture.Shop();

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Orders.Where(o => o.Id < 0).FirstAsync(Ct));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Orders.FirstAsync(o => o.Id < 0, Ct));
        Assert.Throws<InvalidOperationException>(() => db.Orders.First(o => o.Id < 0));
        Assert.Null(await db.Orders.FirstOrDefaultAsync(o => o.Id < 0, Ct));
        Assert.Null(db.Orders.FirstOrDefault(o => o.Id < 0));
        Assert.Equal(2, (await db.Orders.OrderByDescending(o => o.Total).FirstAsync(o => o.CustomerId == 1, Ct)).Id);
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-5")]
    public async Task Single_throws_on_zero_or_many_and_SingleOrDefault_throws_on_many()
    {
        await using var db = Fixture.Shop();

        Assert.Equal(4, (await db.Orders.SingleAsync(o => o.CustomerId == 2, Ct)).Id);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Orders.SingleAsync(o => o.CustomerId == 3, Ct));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Orders.SingleAsync(o => o.CustomerId == 4, Ct));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.Orders.SingleOrDefaultAsync(o => o.CustomerId == 3, Ct));
        Assert.Null(await db.Orders.SingleOrDefaultAsync(o => o.CustomerId == 4, Ct));
        Assert.Throws<InvalidOperationException>(() => db.Orders.Single(o => o.CustomerId == 1));
    }

    [Fact]
    [Trait("Requirement", "QRY-5")]
    public async Task Last_operators_on_an_ordered_query()
    {
        await using var db = Fixture.Shop();

        Assert.Equal(7, (await db.Orders.OrderBy(o => o.Id).LastAsync(Ct)).Id);
        Assert.Equal(3, (await db.Orders.OrderBy(o => o.Id).LastAsync(o => o.CustomerId == 1, Ct)).Id);
        Assert.Null(await db.Orders.OrderBy(o => o.Id).LastOrDefaultAsync(o => o.CustomerId == 4, Ct));
    }

    // ------------------------------------------------------------------ QRY-2: quantifiers and aggregates

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-5")]
    public async Task Any_All_Count_LongCount_Contains()
    {
        await using var db = Fixture.Shop();
        var none = db.Orders.Where(o => o.Id < 0);

        Assert.True(await db.Orders.AnyAsync(Ct));
        Assert.True(await db.Orders.AnyAsync(o => o.Total > 200m, Ct));
        Assert.False(await none.AnyAsync(Ct));
        Assert.True(await db.Orders.AllAsync(o => o.Total > 0m, Ct));
        Assert.False(await db.Orders.AllAsync(o => o.Total > 20m, Ct));
        Assert.True(await none.AllAsync(o => o.Total > 1_000_000m, Ct));
        Assert.Equal(7, await db.Orders.CountAsync(Ct));
        Assert.Equal(3, await db.Orders.CountAsync(o => o.CustomerId == 1, Ct));
        Assert.Equal(7L, await db.Orders.LongCountAsync(Ct));
        Assert.Equal(2L, await db.Orders.LongCountAsync(o => o.Total > 150m, Ct));
        Assert.True(await db.Orders.Select(o => o.Id).ContainsAsync(4, Ct));
        Assert.False(await db.Orders.Select(o => o.Id).ContainsAsync(40, Ct));
        Assert.Equal(7, db.Orders.Count());
        Assert.True(db.Orders.Any(o => o.Note == "gift"));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-5")]
    public async Task Sum_is_exact_for_decimals_and_zero_for_empty_sets()
    {
        await using var db = Fixture.Shop();
        var none = db.Orders.Where(o => o.Id < 0);

        Assert.Equal(AllOrdersTotal, await db.Orders.SumAsync(o => o.Total, Ct));
        Assert.Equal(AllOrdersTotal, await db.Orders.Select(o => o.Total).SumAsync(Ct));
        Assert.Equal(16, await db.OrderLines.SumAsync(l => l.Quantity, Ct));
        Assert.Equal(11, await db.Customers.SumAsync(c => c.Rating, Ct));
        Assert.Equal(0m, await none.SumAsync(o => o.Total, Ct));
        Assert.Equal(0, await none.SumAsync(o => o.Id, Ct));
        Assert.Equal(0, await db.Customers.Where(c => c.Id < 0).SumAsync(c => c.Rating, Ct));
        Assert.Equal(AllOrdersTotal, db.Orders.Sum(o => o.Total));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-5")]
    public async Task Min_Max_Average_on_values()
    {
        await using var db = Fixture.Shop();

        Assert.Equal(250.00m, await db.Orders.MaxAsync(o => o.Total, Ct));
        Assert.Equal(15.50m, await db.Orders.MinAsync(o => o.Total, Ct));
        Assert.Equal(new DateOnly(2026, 6, 30), await db.Orders.MaxAsync(o => o.PlacedOn, Ct));
        Assert.Equal(5, await db.Customers.MaxAsync(c => c.Rating, Ct));
        Assert.Equal(3, await db.Customers.MinAsync(c => c.Rating, Ct));
        Assert.Equal(250.00m, await db.Orders.Select(o => o.Total).MaxAsync(Ct));

        // AVG over an int column is a double, not integer division: (2 + 3 + 4 + 2) / 4.
        Assert.Equal(2.75, await db.OrderLines.Where(l => l.OrderId == 1 || l.OrderId == 4).AverageAsync(l => l.Quantity, Ct), 10);

        // Nulls are ignored: (5 + 3 + 3) / 3.
        var averageRating = await db.Customers.AverageAsync(c => c.Rating, Ct);
        Assert.NotNull(averageRating);
        Assert.Equal(11.0 / 3.0, averageRating.Value, 6);
        Assert.Equal(108.68m, Math.Round(await db.Orders.AverageAsync(o => o.Total, Ct), 2));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-5")]
    public async Task Min_Max_Average_on_empty_sets_follow_EF_semantics()
    {
        await using var db = Fixture.Shop();
        var none = db.Orders.Where(o => o.Id < 0);

        // Non-nullable result over an empty set: "Sequence contains no elements".
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => none.MinAsync(o => o.Total, Ct));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => none.MaxAsync(o => o.Id, Ct));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => none.AverageAsync(o => o.Total, Ct));
        Assert.Throws<InvalidOperationException>(() => none.Max(o => o.Total));

        // Nullable result over an empty set: null.
        Assert.Null(await none.MinAsync(o => (decimal?)o.Total, Ct));
        Assert.Null(await none.MaxAsync(o => (int?)o.Id, Ct));
        Assert.Null(await none.AverageAsync(o => (decimal?)o.Total, Ct));
        Assert.Null(await db.Customers.Where(c => c.Rating == null).MaxAsync(c => c.Rating, Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Distinct_and_count_of_distinct()
    {
        await using var db = Fixture.Shop();

        var cities = await db.Customers.Select(c => c.Address.City).Distinct().ToListAsync(Ct);

        AssertSeq(["Bergen", "Gdańsk", "Kraków", "Oslo"], cities.Order(StringComparer.Ordinal));
        Assert.Equal(4, await db.Orders.Select(o => o.CustomerId).Distinct().CountAsync(Ct));
        Assert.Equal(2, await db.Orders.Select(o => new { o.ShipperId }).Where(x => x.ShipperId != null).Distinct().CountAsync(Ct));
    }

    // ------------------------------------------------------------------ QRY-2: Contains

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-9")]
    public async Task Contains_with_empty_single_and_many_values()
    {
        await using var db = Fixture.Shop();
        List<int> empty = [];
        List<int> one = [4];
        List<int> many = [1, 3, 5, 99];

        Assert.Empty(await db.Orders.Where(o => empty.Contains(o.Id)).ToListAsync(Ct));
        Assert.Equal(7, await db.Orders.CountAsync(o => !empty.Contains(o.Id), Ct));
        AssertSeq([4], (await db.Orders.Where(o => one.Contains(o.Id)).ToListAsync(Ct)).Select(o => o.Id));
        AssertSeq([1, 3, 5], Sorted((await db.Orders.Where(o => many.Contains(o.Id)).ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([2, 4, 6, 7], Sorted((await db.Orders.Where(o => !many.Contains(o.Id)).ToListAsync(Ct)).Select(o => o.Id)));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-9")]
    public async Task Contains_on_local_arrays_compiled_as_span_calls()
    {
        // With C# 14, array.Contains(x) in an expression tree binds to MemoryExtensions.Contains(ReadOnlySpan<T>, T)
        // through an implicit array-to-span conversion. EF Core 10 translates it like Enumerable.Contains.
        await using var db = Fixture.Shop();
        int[] ids = [2, 4, 40];
        string[] names = ["Bob", "Eve"];
        int[] none = [];

        AssertSeq([2, 4], Sorted((await db.Orders.Where(o => ids.Contains(o.Id)).ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([2, 5], Sorted((await db.Customers.Where(c => names.Contains(c.Name)).ToListAsync(Ct)).Select(c => c.Id)));
        Assert.Equal(0, await db.Orders.CountAsync(o => none.Contains(o.Id), Ct));
        Assert.Equal(5, await db.Orders.CountAsync(o => !ids.Contains(o.Id), Ct));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "QRY-9")]
    public async Task Contains_with_3000_values_beyond_the_SQL_Server_parameter_limit()
    {
        await using var db = Fixture.Shop();
        var ids = Enumerable.Range(1, 3000).ToList();
        var evens = Enumerable.Range(0, 3000).Select(i => i * 2).ToList();

        Assert.Equal(7, await db.Orders.CountAsync(o => ids.Contains(o.Id), Ct));
        AssertSeq([2, 4, 6], Sorted((await db.Orders.Where(o => evens.Contains(o.Id)).ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([1, 3, 5, 7], Sorted((await db.Orders.Where(o => !evens.Contains(o.Id)).ToListAsync(Ct)).Select(o => o.Id)));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "VAL-5")]
    public async Task Contains_with_strings_and_converted_enums()
    {
        await using var db = Fixture.Shop();
        List<string> names = ["Alice", "O'Brien", "Dave", "%", ""];
        List<OrderStatus> statuses = [OrderStatus.Paid, OrderStatus.Shipped];

        AssertSeq([1, 4], Sorted((await db.Customers.Where(c => names.Contains(c.Name)).ToListAsync(Ct)).Select(c => c.Id)));
        AssertSeq([1, 2, 4, 6], Sorted((await db.Orders.Where(o => statuses.Contains(o.Status)).ToListAsync(Ct)).Select(o => o.Id)));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Contains_on_a_subquery()
    {
        await using var db = Fixture.Shop();

        var customersWithBigOrders = db.Orders.Where(o => o.Total >= 200m).Select(o => o.CustomerId);
        var ids = (await db.Customers.Where(c => customersWithBigOrders.Contains(c.Id)).ToListAsync(Ct)).Select(c => c.Id);

        AssertSeq([2, 3], Sorted(ids));
    }

    // ------------------------------------------------------------------ QRY-2: joins

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task Join_on_keys()
    {
        await using var db = Fixture.Shop();

        var rows = await db.Orders
            .Join(db.Customers, o => o.CustomerId, c => c.Id, (o, c) => new { o.Id, c.Name })
            .ToListAsync(Ct);

        Assert.Equal(7, rows.Count);
        Assert.Equal("Carol", rows.Single(r => r.Id == 5).Name);
        AssertSeq(["Alice", "Alice", "Alice"], rows.Where(r => r.Id <= 3).Select(r => r.Name));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task GroupJoin_SelectMany_DefaultIfEmpty_is_a_left_join()
    {
        await using var db = Fixture.Shop();

        var rows = await (
            from c in db.Customers
            join o in db.Orders on c.Id equals o.CustomerId into orders
            from o in orders.DefaultIfEmpty()
            select new { c.Name, OrderId = (int?)o.Id })
            .ToListAsync(Ct);

        Assert.Equal(8, rows.Count);
        Assert.Null(Assert.Single(rows, r => r.Name == "Dave").OrderId);
        Assert.Equal(3, rows.Count(r => r.Name == "Alice"));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task LeftJoin_operator_keeps_unmatched_outer_rows()
    {
        await using var db = Fixture.Shop();

        var rows = await db.Customers
            .LeftJoin(db.Orders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Name, OrderId = o == null ? (int?)null : o.Id })
            .ToListAsync(Ct);

        Assert.Equal(8, rows.Count);
        Assert.Null(Assert.Single(rows, r => r.Name == "Dave").OrderId);
        AssertSeq([1, 2, 3], Sorted(rows.Where(r => r.Name == "Alice").Select(r => r.OrderId!.Value)));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task RightJoin_operator_keeps_unmatched_inner_rows()
    {
        await using var db = Fixture.Shop();

        var rows = await db.Orders
            .RightJoin(db.Carriers, o => o.ShipperId, s => (int?)s.Id, (o, s) => new { s.Name, OrderId = o == null ? (int?)null : o.Id })
            .ToListAsync(Ct);

        Assert.Equal(5, rows.Count);
        Assert.Null(Assert.Single(rows, r => r.Name == "Unused").OrderId);
        AssertSeq([1, 4], Sorted(rows.Where(r => r.Name == "FastShip").Select(r => r.OrderId!.Value)));
    }

    // ------------------------------------------------------------------ QRY-2: GroupBy

    [Fact]
    [Trait("Requirement", "QRY-2")]
    public async Task GroupBy_with_aggregate_projection()
    {
        await using var db = Fixture.Shop();

        var groups = await db.Orders
            .GroupBy(o => o.CustomerId)
            .Select(g => new { CustomerId = g.Key, Count = g.Count(), Sum = g.Sum(o => o.Total), Max = g.Max(o => o.Total), Min = g.Min(o => o.Total), Avg = g.Average(o => o.Total) })
            .ToListAsync(Ct);

        AssertSeq([1, 2, 3, 5], Sorted(groups.Select(g => g.CustomerId)));
        var alice = groups.Single(g => g.CustomerId == 1);
        Assert.Equal((3, 165.50m, 120.00m, 15.50m), (alice.Count, alice.Sum, alice.Max, alice.Min));
        Assert.Equal(55.17m, Math.Round(alice.Avg, 2));
        Assert.Equal((2, 349.99m), (groups.Single(g => g.CustomerId == 3).Count, groups.Single(g => g.CustomerId == 3).Sum));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "VAL-5")]
    public async Task GroupBy_on_a_converted_enum_key()
    {
        await using var db = Fixture.Shop();

        var counts = await db.Orders.GroupBy(o => o.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(Ct);

        Assert.Equal(
            [(OrderStatus.Pending, 2), (OrderStatus.Paid, 3), (OrderStatus.Shipped, 1), (OrderStatus.Cancelled, 1)],
            counts.OrderBy(c => c.Key).Select(c => (c.Key, c.Count)));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "REL-2")]
    public async Task GroupBy_composite_key_through_a_navigation_with_having_and_ordering()
    {
        await using var db = Fixture.Shop();

        var groups = await db.Orders
            .GroupBy(o => new { o.Customer.Address.Country, o.Status })
            .Where(g => g.Count() > 1)
            .OrderByDescending(g => g.Sum(o => o.Total))
            .Select(g => new { g.Key.Country, g.Key.Status, Count = g.Count(), Total = g.Sum(o => o.Total) })
            .ToListAsync(Ct);

        Assert.Equal(
            [("NO", OrderStatus.Paid, 2, 230.00m), ("NO", OrderStatus.Pending, 2, 60.75m)],
            groups.Select(g => (g.Country, g.Status, g.Count, g.Total)));
    }

    [Fact]
    [Trait("Requirement", "QRY-2")]
    [Trait("Requirement", "REL-2")]
    public async Task GroupBy_navigation_member_with_sum()
    {
        await using var db = Fixture.Shop();

        var sold = await db.OrderLines
            .GroupBy(l => l.Product.Name)
            .Select(g => new { Name = g.Key, Quantity = g.Sum(l => l.Quantity) })
            .ToDictionaryAsync(x => x.Name, x => x.Quantity, Ct);

        Assert.Equal(new Dictionary<string, int> { ["Pen"] = 3, ["Notebook"] = 3, ["Lamp"] = 5, ["Mug"] = 2, ["Chair"] = 3 }, sold);
    }

    // ------------------------------------------------------------------ QRY-3: set operations and collection projections

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public async Task Concat_keeps_duplicates_and_Union_removes_them()
    {
        await using var db = Fixture.Shop();
        var polish = db.Customers.Where(c => c.Address.Country == "PL").Select(c => c.Name);
        var ratedThree = db.Customers.Where(c => c.Rating == 3).Select(c => c.Name);

        var concat = await polish.Concat(ratedThree).ToListAsync(Ct);
        var union = await polish.Union(ratedThree).ToListAsync(Ct);

        AssertSeq(["Carol", "Carol", "Dave", "Dave"], concat.Order(StringComparer.Ordinal));
        AssertSeq(["Carol", "Dave"], union.Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public async Task Intersect_and_Except()
    {
        await using var db = Fixture.Shop();
        var norwegian = db.Customers.Where(c => c.Address.Country == "NO").Select(c => c.Name);
        var rated = db.Customers.Where(c => c.Rating != null).Select(c => c.Name);

        AssertSeq(["Alice"], await norwegian.Intersect(rated).ToListAsync(Ct));
        AssertSeq(["Bob", "Eve"], (await norwegian.Except(rated).ToListAsync(Ct)).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public async Task Union_of_entities_then_ordering_and_paging()
    {
        await using var db = Fixture.Shop();

        var ids = await db.Orders.Where(o => o.Total > 100m)
            .Union(db.Orders.Where(o => o.Status == OrderStatus.Paid))
            .OrderBy(o => o.Id)
            .Skip(1)
            .Select(o => o.Id)
            .ToListAsync(Ct);

        AssertSeq([2, 4, 6], ids);
    }

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public async Task Collection_projection_inside_select()
    {
        await using var db = Fixture.Shop();

        var orders = await db.Orders
            .OrderBy(o => o.Id)
            .Select(o => new { o.Id, Quantities = o.Lines.OrderBy(l => l.Id).Select(l => l.Quantity).ToList() })
            .ToListAsync(Ct);

        Assert.Equal(7, orders.Count);
        AssertSeq([2, 3], orders[0].Quantities);
        Assert.Empty(orders[2].Quantities);
        AssertSeq([2, 1], orders[5].Quantities);
        Assert.Empty(orders[6].Quantities);
    }

    [Fact]
    [Trait("Requirement", "QRY-3")]
    public async Task Nested_collection_projection_of_dtos()
    {
        await using var db = Fixture.Shop();

        var customers = await db.Customers
            .Where(c => c.Id <= 2)
            .OrderBy(c => c.Id)
            .Select(c => new
            {
                c.Name,
                Orders = c.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Skus = o.Lines.Select(l => l.Product.Sku).ToList() }).ToList(),
            })
            .ToListAsync(Ct);

        AssertSeq([1, 2, 3], customers[0].Orders.Select(o => o.Id));
        AssertSeq(["SKU-1", "SKU-2"], customers[0].Orders[0].Skus.Order(StringComparer.Ordinal));
        Assert.Empty(customers[0].Orders[2].Skus);
        AssertSeq(["SKU-3", "SKU-4"], customers[1].Orders.Single().Skus.Order(StringComparer.Ordinal));
    }
}

[Collection(PostgreSqlSpecCollection.Name)]
public sealed class PostgreSqlQrySpecTests(PostgreSqlSpecFixture fixture) : QrySpecTests(fixture);

[Collection(SqlServerSpecCollection.Name)]
public sealed class SqlServerQrySpecTests(SqlServerSpecFixture fixture) : QrySpecTests(fixture);
