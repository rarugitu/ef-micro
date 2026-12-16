using Rarugitu.EfMicro.AotSample.Model;

namespace Rarugitu.EfMicro.AotSample;

/// <summary>Reference navigations become joins, collection navigations subqueries / EXISTS (REL-2, REL-7).</summary>
internal sealed class NavigationSection : ISampleSection
{
    public string Name => "Navigations in predicates, ordering and projections";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        runner.Equal(2, await db.Orders.CountAsync(o => o.Customer!.Address.City == "Berlin"), "reference navigation into a complex type");
        runner.Equal(3, await db.OrderLines.CountAsync(l => l.Order!.Customer!.Name == "Bob"), "two reference navigation levels");
        runner.Sequence(["Ada", "Bob", "Bob", "Cy"], await db.Orders.OrderBy(o => o.Customer!.Name).ThenBy(o => o.Total).Select(o => o.Customer!.Name).ToListAsync(), "navigation in OrderBy and Select");

        runner.Sequence(["Ada", "Bob", "Cy"], await Names(db.Customers.Where(c => c.Orders.Any())), "collection Any");
        runner.Sequence(["Dee"], await Names(db.Customers.Where(c => !c.Orders.Any())), "negated collection Any");
        runner.Sequence(["Bob"], await Names(db.Customers.Where(c => c.Orders.Count >= 2)), "collection Count");
        runner.Sequence(["Ada", "Cy", "Dee"], await Names(db.Customers.Where(c => c.Orders.All(o => o.Total > 20m))), "collection All");
        runner.Sequence(["Cy"], await Names(db.Customers.Where(c => c.Orders.Any(o => o.Lines.Any(l => l.Sku == "C-1")))), "nested collection Any");
        runner.Sequence(["Cy"], await Names(db.Customers.Where(c => c.Orders.Sum(o => o.Total) < 50m && c.Orders.Max(o => (decimal?)o.Total) > 30m)), "collection Sum and Max");

        // Many-to-many through the explicit join entity (REL-7).
        runner.Equal(1, await db.Products.CountAsync(p => p.Tags.Any(pt => pt.Tag!.Label == "aot")), "many-to-many through the join entity");
        runner.Sequence(["aot"], await db.ProductTags.Where(pt => pt.Product!.Name == "AOT widget").Select(pt => pt.Tag!.Label).ToListAsync(), "join entity navigations");
    }

    private static async Task<List<string>> Names(IQueryable<Customer> query) => (await query.Select(c => c.Name).ToListAsync()).Order().ToList();
}

/// <summary>
/// Include / ThenInclude with inverse fix-up and identity resolution, filtered Include, split queries, many-to-many
/// (REL-3, REL-4, REL-5a, REL-6, REL-7).
/// </summary>
internal sealed class IncludeSection : ISampleSection
{
    public string Name => "Include, ThenInclude, filtered Include, AsSplitQuery";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();
        var bob = SeedData.Bob.Id;

        // Reference Include: one Customer instance per key within a query, never shared between queries (REL-4).
        var orders = await db.Orders.Include(o => o.Customer).Where(o => o.CustomerId == bob).OrderBy(o => o.Total).ToListAsync();
        var again = await db.Orders.Include(o => o.Customer).Where(o => o.CustomerId == bob).OrderBy(o => o.Total).ToListAsync();
        runner.Check(orders.Count == 2 && orders[0].Customer is { Name: "Bob" }, "reference Include");
        runner.Check(ReferenceEquals(orders[0].Customer, orders[1].Customer), "identity resolution within one query");
        runner.Check(!ReferenceEquals(orders[0].Customer, again[0].Customer) && !ReferenceEquals(orders[0], again[0]), "no instance is shared between queries");
        runner.Equal(2, orders[0].Customer!.Orders.Count, "inverse collection fix-up");

        // Collection Include + ThenInclude (single query; split below). Inverse references point at the loaded parent (REL-3).
        var split = await db.Customers.Include(c => c.Orders).ThenInclude(o => o.Lines).AsSplitQuery().OrderBy(c => c.Name).ToListAsync();
        var bobLoaded = split[1];
        runner.Check(bobLoaded.Name == "Bob" && bobLoaded.Orders.Count == 2, "collection Include (split)");
        runner.Check(bobLoaded.Orders.All(o => ReferenceEquals(o.Customer, bobLoaded)), "inverse references fixed up");
        runner.Sequence(["A-1", "B-1", "B-2"], bobLoaded.Orders.SelectMany(o => o.Lines).Select(l => l.Sku).Order(), "ThenInclude (split)");
        runner.Check(bobLoaded.Orders.SelectMany(o => o.Lines).All(l => l.Order is not null && ReferenceEquals(l.Order.Customer, bobLoaded)), "ThenInclude inverse references");
        runner.Check(split[3].Orders.Count == 0 && split[0].Orders.Single().Lines.Count == 0, "empty collections are loaded empty");

        var single = await db.Customers.Include(c => c.Orders).AsSingleQuery().OrderBy(c => c.Name).ToListAsync();
        runner.Sequence(split.Select(c => c.Orders.Count), single.Select(c => c.Orders.Count), "single and split queries load the same collections");

        // Root paging applies to parents, not joined rows.
        var paged = await db.Customers.OrderBy(c => c.Name).Skip(1).Take(2).Include(c => c.Orders).ToListAsync();
        runner.Sequence(["Bob:2", "Cy:1"], paged.Select(c => $"{c.Name}:{c.Orders.Count}"), "paging with a collection Include");

        // Filtered Include (REL-6), single and split.
        var filtered = await db.Customers.Include(c => c.Orders.Where(o => o.Total > 5m).OrderByDescending(o => o.Total).Take(1)).OrderBy(c => c.Name).ToListAsync();
        var filteredSplit = await db.Customers.Include(c => c.Orders.Where(o => o.Total > 5m).OrderByDescending(o => o.Total).Take(1)).AsSplitQuery().OrderBy(c => c.Name).ToListAsync();
        runner.Sequence(["Ada:99.90", "Bob:25.50", "Cy:40.00", "Dee:"], filtered.Select(c => $"{c.Name}:{string.Join(",", c.Orders.Select(o => o.Total))}"), "filtered Include with Where/OrderBy/Take");
        runner.Sequence(filtered.Select(c => c.Orders.Count), filteredSplit.Select(c => c.Orders.Count), "filtered Include, split");

        // ThenInclude through the many-to-many join entity (REL-7): the same Tag instance per key.
        var products = await db.Products.Include(p => p.Tags).ThenInclude(pt => pt.Tag).ToListAsync();
        runner.Check(products.Count == 1 && products[0].Tags.Single().Tag?.Label == "aot", "Include through the join entity");
        runner.Check(ReferenceEquals(products[0].Tags.Single().Product, products[0]), "join entity inverse reference");

        var lines = await db.OrderLines.Include(l => l.Order).ThenInclude(o => o!.Customer).Where(l => l.Order!.CustomerId == bob).ToListAsync();
        runner.Check(lines.Count == 3 && lines.Select(l => l.Order!.Customer).Distinct().Count() == 1, "reference ThenInclude with identity resolution");
    }
}

/// <summary>Named filters, context-member tenant filter, IgnoreQueryFilters, filters in Include/navigations/FindAsync/bulk and entity writes (FLT-1..FLT-6).</summary>
internal sealed class QueryFilterSection : ISampleSection
{
    public string Name => "Global query filters (soft delete + tenant)";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();
        await using var tenant2 = runner.CreateContext();
        tenant2.TenantId = 2;

        runner.Sequence(["Old memo", "Plan"], await Titles(db.Documents), "both filters apply (tenant 1)");
        runner.Sequence(["Secret"], await Titles(tenant2.Documents), "the tenant is read per context instance (FLT-3)");
        runner.Sequence(["Budget", "Old memo", "Plan", "Secret"], await Titles(db.Documents.IgnoreQueryFilters()), "IgnoreQueryFilters() lifts every filter");
        runner.Sequence(["Budget", "Old memo", "Plan"], await Titles(db.Documents.IgnoreQueryFilters([SampleContext.SoftDelete])), "IgnoreQueryFilters by name: SoftDelete");
        runner.Sequence(["Old memo", "Plan", "Secret"], await Titles(db.Documents.IgnoreQueryFilters([SampleContext.Tenant])), "IgnoreQueryFilters by name: Tenant");

        // FLT-2: Include, navigations, subqueries and FindAsync.
        var folders = await db.Folders.Include(f => f.Documents).OrderBy(f => f.Name).ToListAsync();
        runner.Sequence(["Archive:Old memo", "Inbox:Plan"], folders.Select(f => f.Name + ":" + string.Join(",", f.Documents.Select(d => d.Title))), "filters apply inside Include");
        var unfiltered = await db.Folders.Include(f => f.Documents).IgnoreQueryFilters().SingleAsync(f => f.Name == "Inbox");
        runner.Equal(3, unfiltered.Documents.Count, "IgnoreQueryFilters on the root lifts filters in Include");
        runner.Sequence([1, 1], (await db.Folders.OrderBy(f => f.Name).Select(f => f.Documents.Count).ToListAsync()), "filters apply in collection subqueries");
        runner.Equal(0, await db.Folders.CountAsync(f => f.Documents.Any(d => d.Title == "Secret")), "another tenant's rows are invisible through navigations");
        runner.Check(await db.Documents.FindAsync(SeedData.Budget.Id) is null, "FindAsync applies the soft-delete filter");
        runner.Check(await db.Documents.FindAsync(SeedData.Secret.Id) is null, "FindAsync applies the tenant filter");
        runner.Equal("Secret", (await tenant2.Documents.FindAsync(SeedData.Secret.Id))?.Title, "FindAsync in the other tenant");

        // Filters apply to ExecuteUpdate (WRT-5): only tenant 1's visible rows are touched.
        runner.Equal(2, await db.Documents.ExecuteUpdateAsync(s => s.SetProperty(d => d.Flags, d => d.Flags)), "ExecuteUpdateAsync applies filters");

        // FLT-5: the Tenant filter (applyToWrites) guards UpdateAsync/DeleteAsync; SoftDelete does not.
        var secret = (await tenant2.Documents.FindAsync(SeedData.Secret.Id))!;
        secret.Title = "Hacked";
        await runner.ThrowsAsync<MicroConcurrencyException>(() => db.Documents.UpdateAsync(secret), "UpdateAsync of another tenant's row affects nothing");
        await runner.ThrowsAsync<MicroConcurrencyException>(() => db.Documents.DeleteAsync(secret), "DeleteAsync of another tenant's row affects nothing");
        runner.Equal("Secret", (await tenant2.Documents.FindAsync(SeedData.Secret.Id))?.Title, "the other tenant's row is unchanged");

        var budget = await db.Documents.IgnoreQueryFilters([SampleContext.SoftDelete]).SingleAsync(d => d.Id == SeedData.Budget.Id);
        budget.Title = "Budget v2";
        await db.Documents.UpdateAsync(budget);
        runner.Equal("Budget v2", (await db.Documents.IgnoreQueryFilters().SingleAsync(d => d.Id == SeedData.Budget.Id)).Title, "the soft-delete filter does not apply to entity writes");
    }

    private static async Task<List<string>> Titles(IQueryable<Document> query) => (await query.Select(d => d.Title).ToListAsync()).Order().ToList();
}
