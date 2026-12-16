// Some tests deliberately include several collections in one query (REL-5 default single-query behavior).
#pragma warning disable EFM1004

using Microsoft.Extensions.Logging;
using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

/// <summary>
/// REL: relationships. Shop seed: Alice(1) has orders 1,2,3; Bob(2) 4; Carol(3) 5,6; Dave(4) none; Eve(5) 7.
/// Lines: o1 {Pen x2, Notebook x3}, o2 {Chair}, o4 {Lamp x4, Mug x2}, o5 {Pen}, o6 {Chair x2, Lamp}. Orders 3 and 7 have none.
/// Shippers: o1,o4 FastShip; o2,o6 SlowBoat; o3,o5,o7 none. Profiles: Alice, Carol.
/// </summary>
public abstract class RelSpecTests(SpecFixture fixture) : SpecTestBase(fixture)
{
    // ------------------------------------------------------------------ REL-1

    [Fact]
    [Trait("Requirement", "REL-1")]
    [Trait("Requirement", "MAP-2")]
    public async Task Self_reference_configured_with_ForeignKey_and_InverseProperty()
    {
        await using var db = Fixture.Shop();

        var mid = await db.Employees.Include(e => e.Manager).Include(e => e.Reports).SingleAsync(e => e.Name == "Mid", Ct);

        Assert.Equal("Boss", mid.Manager?.Name);
        Assert.Equal(["Low1", "Low2"], mid.Reports.Select(r => r.Name).Order(StringComparer.Ordinal));
        Assert.All(mid.Reports, r => Assert.Same(mid, r.Manager));
    }

    [Fact]
    [Trait("Requirement", "REL-1")]
    [Trait("Requirement", "MAP-2")]
    public async Task Two_relationships_to_one_type_are_told_apart_by_InverseProperty()
    {
        await using var db = Fixture.Shop();

        var waw = await db.Airports.Include(a => a.Departures).Include(a => a.Arrivals).SingleAsync(a => a.Code == "WAW", Ct);
        var toWaw = await db.Flights.Where(f => f.Destination.Code == "WAW").Select(f => new { f.Number, Origin = f.Origin.Code }).SingleAsync(Ct);

        Assert.Equal(["LO3901", "LO481"], waw.Departures.Select(f => f.Number).Order(StringComparer.Ordinal));
        Assert.Equal(["LO482"], waw.Arrivals.Select(f => f.Number));
        Assert.Equal(("LO482", "OSL"), (toWaw.Number, toWaw.Origin));
    }

    [Fact]
    [Trait("Requirement", "REL-1")]
    public async Task One_to_one_configured_with_the_fluent_api()
    {
        await using var db = Fixture.Shop();

        var customers = await db.Customers.Include(c => c.Profile).OrderBy(c => c.Id).ToListAsync(Ct);
        var profile = await db.CustomerProfiles.Include(p => p.Customer).SingleAsync(p => p.Bio == "Lamp collector", Ct);

        Assert.Equal("Loves pens", customers[0].Profile?.Bio);
        Assert.Null(customers[1].Profile);
        Assert.Same(customers[0], customers[0].Profile!.Customer);
        Assert.Equal("Carol", profile.Customer?.Name);
    }

    // ------------------------------------------------------------------ REL-2

    [Fact]
    [Trait("Requirement", "REL-2")]
    public async Task Required_reference_navigation_in_where_and_select()
    {
        await using var db = Fixture.Shop();

        var polish = await db.Orders.Where(o => o.Customer.Address.Country == "PL").ToListAsync(Ct);
        var names = await db.Orders.OrderBy(o => o.Id).Select(o => o.Customer.Name).ToListAsync(Ct);

        AssertSeq([5, 6], Sorted(polish.Select(o => o.Id)));
        AssertSeq(["Alice", "Alice", "Alice", "Bob", "Carol", "Carol", "Eve"], names);
    }

    [Fact]
    [Trait("Requirement", "REL-2")]
    public async Task Optional_reference_navigation_keeps_rows_without_a_related_entity()
    {
        await using var db = Fixture.Shop();

        // A LEFT JOIN: orders without a shipper are still returned when the shipper is only projected.
        var rows = await db.Orders.OrderBy(o => o.Id).Select(o => new { o.Id, Shipper = o.Shipper != null ? o.Shipper.Name : null }).ToListAsync(Ct);
        var propagated = await db.Orders.OrderBy(o => o.Id).Select(o => o.Shipper!.Name).ToListAsync(Ct);

        AssertSeq([1, 2, 3, 4, 5, 6, 7], rows.Select(r => r.Id));
        AssertSeq(["FastShip", "SlowBoat", null, "FastShip", null, "SlowBoat", null], rows.Select(r => r.Shipper));
        AssertSeq(["FastShip", "SlowBoat", null, "FastShip", null, "SlowBoat", null], propagated);
    }

    [Fact]
    [Trait("Requirement", "REL-2")]
    public async Task Optional_reference_navigation_in_predicates()
    {
        await using var db = Fixture.Shop();

        AssertSeq([3, 5, 7], Sorted((await db.Orders.Where(o => o.Shipper == null).ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([1, 4], Sorted((await db.Orders.Where(o => o.Shipper!.Name == "FastShip").ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([2, 3, 5, 6, 7], Sorted((await db.Orders.Where(o => o.Shipper!.Name != "FastShip").ToListAsync(Ct)).Select(o => o.Id)));
        AssertSeq([4], Sorted((await db.Products.Where(p => p.Category == null).ToListAsync(Ct)).Select(p => p.Id)));
        AssertSeq([1, 2], Sorted((await db.Products.Where(p => p.Category!.Name == "Office").ToListAsync(Ct)).Select(p => p.Id)));
    }

    [Fact]
    [Trait("Requirement", "REL-2")]
    public async Task Multi_level_reference_navigations()
    {
        await using var db = Fixture.Shop();

        var aliceLines = await db.OrderLines.Where(l => l.Order.Customer.Name == "Alice").ToListAsync(Ct);
        var categories = await db.OrderLines.Where(l => l.Order.Customer.Address.Country == "PL").Select(l => l.Product.Category!.Name).ToListAsync(Ct);

        AssertSeq([1, 2, 3], Sorted(aliceLines.Select(l => l.Id)));
        AssertSeq(["Home", "Home", "Office"], categories.Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "REL-2")]
    public async Task Collection_navigation_with_Any_All_Count_Sum()
    {
        await using var db = Fixture.Shop();

        AssertSeq([1, 2, 3], Sorted((await db.Customers.Where(c => c.Orders.Any(o => o.Total > 100m)).ToListAsync(Ct)).Select(c => c.Id)));
        AssertSeq([4], Sorted((await db.Customers.Where(c => !c.Orders.Any()).ToListAsync(Ct)).Select(c => c.Id)));
        AssertSeq([1, 3], Sorted((await db.Customers.Where(c => c.Orders.Count() >= 2).ToListAsync(Ct)).Select(c => c.Id)));

        // All over an empty collection is true: Dave qualifies.
        AssertSeq([2, 4], Sorted((await db.Customers.Where(c => c.Orders.All(o => o.Status == OrderStatus.Paid)).ToListAsync(Ct)).Select(c => c.Id)));
        AssertSeq([2, 3], Sorted((await db.Customers.Where(c => c.Orders.Sum(o => o.Total) > 199m).ToListAsync(Ct)).Select(c => c.Id)));
    }

    [Fact]
    [Trait("Requirement", "REL-2")]
    public async Task Walkthrough_summary_projection_with_collection_aggregates()
    {
        await using var db = Fixture.Shop();

        var summaries = await db.Customers
            .Where(c => c.Orders.Any())
            .OrderBy(c => c.Id)
            .Select(c => new CustomerSummary(c.Id, c.Name, c.Orders.Count(), c.Orders.Sum(o => o.Total)))
            .ToListAsync(Ct);

        AssertSeq(
            [new CustomerSummary(1, "Alice", 3, 165.50m), new CustomerSummary(2, "Bob", 1, 200.00m), new CustomerSummary(3, "Carol", 2, 349.99m), new CustomerSummary(5, "Eve", 1, 45.25m)],
            summaries);
    }

    [Fact]
    [Trait("Requirement", "REL-2")]
    [Trait("Requirement", "REL-7")]
    public async Task Navigations_through_a_join_entity()
    {
        await using var db = Fixture.Shop();

        var writing = await db.Products.Where(p => p.ProductTags.Any(pt => pt.Tag.Name == "writing")).ToListAsync(Ct);
        var counts = await db.Tags.OrderBy(t => t.TagId).Select(t => new { t.Name, Count = t.ProductTags.Count() }).ToListAsync(Ct);

        AssertSeq([1, 2], Sorted(writing.Select(p => p.Id)));
        AssertSeq([("writing", 2), ("paper", 1), ("light", 1), ("unused", 0)], counts.Select(c => (c.Name, c.Count)));
    }

    // ------------------------------------------------------------------ REL-3

    [Fact]
    [Trait("Requirement", "REL-3")]
    public async Task Include_collection_loads_children_and_connects_the_inverse()
    {
        await using var db = Fixture.Shop();

        var customers = await db.Customers.Include(c => c.Orders).OrderBy(c => c.Id).ToListAsync(Ct);

        Assert.Equal(5, customers.Count);
        AssertSeq([1, 2, 3], Sorted(customers[0].Orders.Select(o => o.Id)));
        AssertSeq([5, 6], Sorted(customers[2].Orders.Select(o => o.Id)));
        Assert.All(customers, c => Assert.All(c.Orders, o => Assert.Same(c, o.Customer)));
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    public async Task Include_with_no_children_gives_an_empty_collection_not_null()
    {
        await using var db = Fixture.Shop();

        var dave = await db.Customers.Include(c => c.Orders).SingleAsync(c => c.Name == "Dave", Ct);
        var order3 = await db.Orders.Include(o => o.Lines).SingleAsync(o => o.Id == 3, Ct);

        Assert.NotNull(dave.Orders);
        Assert.Empty(dave.Orders);
        Assert.NotNull(order3.Lines);
        Assert.Empty(order3.Lines);
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    public async Task Include_optional_reference_that_is_missing_keeps_the_root()
    {
        await using var db = Fixture.Shop();

        var orders = await db.Orders.Include(o => o.Shipper).OrderBy(o => o.Id).ToListAsync(Ct);

        Assert.Equal(7, orders.Count);
        Assert.Null(orders[2].Shipper);
        Assert.Equal("FastShip", orders[0].Shipper?.Name);
        Assert.Equal("SlowBoat", orders[5].Shipper?.Name);
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    public async Task ThenInclude_over_several_levels()
    {
        await using var db = Fixture.Shop();

        var alice = await db.Customers
            .Include(c => c.Orders).ThenInclude(o => o.Lines).ThenInclude(l => l.Product).ThenInclude(p => p.Category)
            .SingleAsync(c => c.Id == 1, Ct);

        var order1 = alice.Orders.Single(o => o.Id == 1);
        Assert.Equal(["Notebook", "Pen"], order1.Lines.Select(l => l.Product.Name).Order(StringComparer.Ordinal));
        Assert.All(order1.Lines, l => Assert.Equal("Office", l.Product.Category?.Name));
        Assert.All(order1.Lines, l => Assert.Same(order1, l.Order));
        Assert.Equal("Home", alice.Orders.Single(o => o.Id == 2).Lines.Single().Product.Category?.Name);
        Assert.Empty(alice.Orders.Single(o => o.Id == 3).Lines);
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    public async Task Include_multiple_branches()
    {
        await using var db = Fixture.Shop();

        var orders = await db.Orders
            .Include(o => o.Customer).ThenInclude(c => c.Profile)
            .Include(o => o.Lines).ThenInclude(l => l.Product)
            .Include(o => o.Shipper)
            .Where(o => o.CustomerId == 3)
            .OrderBy(o => o.Id)
            .ToListAsync(Ct);

        Assert.Equal(2, orders.Count);
        Assert.Same(orders[0].Customer, orders[1].Customer);
        Assert.Equal("Lamp collector", orders[0].Customer.Profile?.Bio);
        Assert.Null(orders[0].Shipper);
        Assert.Equal("SlowBoat", orders[1].Shipper?.Name);
        Assert.Equal(["Chair", "Lamp"], orders[1].Lines.Select(l => l.Product.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    public async Task Include_with_take_on_the_root_limits_roots_not_children()
    {
        await using var db = Fixture.Shop();

        var customers = await db.Customers.Include(c => c.Orders).OrderBy(c => c.Id).Take(2).ToListAsync(Ct);
        var skipped = await db.Customers.Include(c => c.Orders).OrderBy(c => c.Id).Skip(2).Take(1).ToListAsync(Ct);

        AssertSeq([1, 2], customers.Select(c => c.Id));
        Assert.Equal(3, customers[0].Orders.Count);
        Assert.Single(customers[1].Orders);
        Assert.Equal("Carol", Assert.Single(skipped).Name);
        Assert.Equal(2, skipped[0].Orders.Count);
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    public async Task Include_with_First_and_Single_loads_the_whole_collection()
    {
        await using var db = Fixture.Shop();

        var first = await db.Customers.Include(c => c.Orders).OrderBy(c => c.Id).FirstAsync(Ct);
        var single = await db.Orders.Include(o => o.Lines).SingleAsync(o => o.Id == 4, Ct);
        var found = await db.Customers.Include(c => c.Orders).FirstOrDefaultAsync(c => c.Name == "Carol", Ct);

        Assert.Equal(3, first.Orders.Count);
        Assert.Equal(2, single.Lines.Count);
        Assert.Equal(2, found?.Orders.Count);
    }

    [Fact]
    [Trait("Requirement", "REL-3")]
    public async Task Include_by_string_path()
    {
        await using var db = Fixture.Shop();

        var order = await db.Orders.Include("Lines.Product").Include("Customer").SingleAsync(o => o.Id == 4, Ct);

        Assert.Equal("Bob", order.Customer.Name);
        Assert.Equal(["Lamp", "Mug"], order.Lines.Select(l => l.Product.Name).Order(StringComparer.Ordinal));
    }

    // ------------------------------------------------------------------ REL-4

    [Fact]
    [Trait("Requirement", "REL-4")]
    public async Task Same_key_within_one_query_gives_one_instance()
    {
        await using var db = Fixture.Shop();

        var orders = await db.Orders.Include(o => o.Customer).Include(o => o.Lines).ThenInclude(l => l.Product).OrderBy(o => o.Id).ToListAsync(Ct);

        Assert.Same(orders[0].Customer, orders[1].Customer);
        Assert.Same(orders[0].Customer, orders[2].Customer);
        Assert.NotSame(orders[0].Customer, orders[3].Customer);

        // Chair (product 5) appears in orders 2 and 6, Pen (product 1) in orders 1 and 5.
        Assert.Same(orders[1].Lines.Single().Product, orders[5].Lines.Single(l => l.ProductId == 5).Product);
        Assert.Same(orders[0].Lines.Single(l => l.ProductId == 1).Product, orders[4].Lines.Single().Product);
    }

    [Fact]
    [Trait("Requirement", "REL-4")]
    public async Task Same_key_in_a_projected_navigation_gives_one_instance()
    {
        await using var db = Fixture.Shop();

        var customers = await db.Orders.Where(o => o.CustomerId == 1).Select(o => o.Customer).ToListAsync(Ct);

        Assert.Equal(3, customers.Count);
        Assert.Same(customers[0], customers[1]);
        Assert.Same(customers[1], customers[2]);
    }

    [Fact]
    [Trait("Requirement", "REL-4")]
    public async Task Two_queries_never_share_instances()
    {
        await using var db = Fixture.Shop();

        var first = await db.Customers.SingleAsync(c => c.Id == 1, Ct);
        var second = await db.Customers.SingleAsync(c => c.Id == 1, Ct);
        var viaInclude = (await db.Orders.Include(o => o.Customer).FirstAsync(o => o.Id == 1, Ct)).Customer;

        Assert.NotSame(first, second);
        Assert.NotSame(first, viaInclude);
        Assert.Equal(first.Name, viaInclude.Name);
    }

    // ------------------------------------------------------------------ REL-5 / REL-5a

    [Fact]
    [Trait("Requirement", "REL-5")]
    public async Task Two_collection_includes_run_as_one_statement_and_log_a_split_query_warning()
    {
        var (factory, logs) = CaptureLogs();
        using var _ = factory;
        await using var db = Fixture.Shop(o => o.UseLoggerFactory(factory));

        var customers = await db.Customers.Include(c => c.Orders).ThenInclude(o => o.Lines).ToListAsync(Ct);

        Assert.Equal(5, customers.Count);
        Assert.Single(LoggedStatements(logs));
        Assert.Contains(logs.Messages, m => m.Level == LogLevel.Warning && m.Message.Contains("AsSplitQuery", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "REL-5")]
    public async Task One_collection_include_does_not_warn()
    {
        var (factory, logs) = CaptureLogs();
        using var _ = factory;
        await using var db = Fixture.Shop(o => o.UseLoggerFactory(factory));

        await db.Customers.Include(c => c.Orders).ThenInclude(o => o.Customer).ToListAsync(Ct);

        Assert.DoesNotContain(logs.Messages, m => m.Level == LogLevel.Warning && m.Message.Contains("AsSplitQuery", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "REL-5a")]
    public async Task AsSplitQuery_gives_the_same_graph_as_a_single_query_using_several_statements()
    {
        var (factory, logs) = CaptureLogs();
        using var _ = factory;
        await using var db = Fixture.Shop(o => o.UseLoggerFactory(factory));

        var single = await db.Customers.Include(c => c.Orders).ThenInclude(o => o.Lines).Include(c => c.Profile)
            .AsSingleQuery().OrderBy(c => c.Id).ToListAsync(Ct);
        logs.Messages.Clear();
        var split = await db.Customers.Include(c => c.Orders).ThenInclude(o => o.Lines).Include(c => c.Profile)
            .AsSplitQuery().OrderBy(c => c.Id).ToListAsync(Ct);

        Assert.True(LoggedStatements(logs).Length >= 2, "A split query loads each collection Include in its own statement.");
        Assert.DoesNotContain(logs.Messages, m => m.Level == LogLevel.Warning && m.Message.Contains("AsSplitQuery", StringComparison.Ordinal));
        AssertSeq(single.Select(Shape).ToArray(), split.Select(Shape));
        Assert.All(split, c => Assert.All(c.Orders, o => Assert.Same(c, o.Customer)));

        static string Shape(Customer c)
            => $"{c.Id}:{c.Profile?.Bio}:" + string.Join(",", c.Orders.OrderBy(o => o.Id).Select(o => $"{o.Id}[{string.Join("+", o.Lines.OrderBy(l => l.Id).Select(l => l.Id))}]"));
    }

    [Fact]
    [Trait("Requirement", "REL-5a")]
    public async Task AsSplitQuery_with_paging_on_the_root()
    {
        await using var db = Fixture.Shop();

        var customers = await db.Customers.Include(c => c.Orders).ThenInclude(o => o.Lines)
            .AsSplitQuery().OrderBy(c => c.Id).Skip(1).Take(2).ToListAsync(Ct);

        AssertSeq([2, 3], customers.Select(c => c.Id));
        Assert.Equal(2, customers[0].Orders.Single().Lines.Count);
        AssertSeq([5, 6], Sorted(customers[1].Orders.Select(o => o.Id)));
    }

    // ------------------------------------------------------------------ REL-6

    [Fact]
    [Trait("Requirement", "REL-6")]
    public async Task Filtered_include_with_where_orderby_take()
    {
        await using var db = Fixture.Shop();

        var customers = await db.Customers
            .Include(c => c.Orders.Where(o => o.Total > 50m).OrderByDescending(o => o.Total).Take(1))
            .OrderBy(c => c.Id)
            .ToListAsync(Ct);

        AssertSeq([[2], [4], [6], [], []], customers.Select(c => c.Orders.Select(o => o.Id).ToArray()));
    }

    [Fact]
    [Trait("Requirement", "REL-6")]
    public async Task Filtered_include_with_skip_and_then_include()
    {
        await using var db = Fixture.Shop();

        var alice = await db.Customers
            .Include(c => c.Orders.OrderBy(o => o.Id).Skip(1)).ThenInclude(o => o.Lines)
            .SingleAsync(c => c.Id == 1, Ct);

        AssertSeq([2, 3], alice.Orders.Select(o => o.Id));
        Assert.Single(alice.Orders[0].Lines);
    }

    // ------------------------------------------------------------------ REL-7

    [Fact]
    [Trait("Requirement", "REL-7")]
    public async Task Many_to_many_through_an_explicit_join_entity()
    {
        await using var db = Fixture.Shop();

        var products = await db.Products.Include(p => p.ProductTags).ThenInclude(pt => pt.Tag).OrderBy(p => p.Id).ToListAsync(Ct);
        var writing = await db.Tags.Include(t => t.ProductTags).ThenInclude(pt => pt.Product).SingleAsync(t => t.Name == "writing", Ct);

        AssertSeq(["paper", "writing"], products[1].ProductTags.Select(pt => pt.Tag.Name).Order(StringComparer.Ordinal));
        Assert.Empty(products[3].ProductTags);
        AssertSeq(["Notebook", "Pen"], writing.ProductTags.Select(pt => pt.Product.Name).Order(StringComparer.Ordinal));

        // The "writing" tag instance is shared by both products that carry it.
        Assert.Same(products[0].ProductTags.Single().Tag, products[1].ProductTags.Single(pt => pt.TagId == 1).Tag);
    }
}

[Collection(PostgreSqlSpecCollection.Name)]
public sealed class PostgreSqlRelSpecTests(PostgreSqlSpecFixture fixture) : RelSpecTests(fixture);

[Collection(SqlServerSpecCollection.Name)]
public sealed class SqlServerRelSpecTests(SqlServerSpecFixture fixture) : RelSpecTests(fixture);
