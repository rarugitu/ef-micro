using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Rarugitu.EfMicro.AotSample.Model;

namespace Rarugitu.EfMicro.AotSample;

// LINQ operator groups over the seeded data (QRY-2..QRY-12). Projections other than entities are built by expression
// shapers, which NativeAOT runs through the expression interpreter.

/// <summary>Select into entities, scalars, anonymous types, records, member-init DTOs and complex types; ?: and ?? (QRY-2, QRY-8).</summary>
internal sealed class ProjectionSection : ISampleSection
{
    public string Name => "Projections (anonymous, DTO, record, complex, client eval)";

    public bool NeedsDatabase => true;

    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = AotJustification.ProjectionTrees)]
    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();
        var bob = SeedData.Bob.Id;

        var entity = await db.Customers.SingleAsync(c => c.Id == bob);
        runner.Check(entity.Name == "Bob" && entity.Address.City == "Berlin" && entity.Address.PostCode is null, "entity projection");

        runner.Sequence(["Ada", "Bob", "Cy", "Dee"], await db.Customers.OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(), "scalar projection");

        var largeId = SeedData.BobLarge.Id;
        var anonymous = await db.Orders
            .Where(o => o.Id == largeId)
            .Select(o => new { o.Id, Doubled = o.Total * 2, Customer = new { o.Customer!.Name, o.Customer.Address.City }, LineCount = o.Lines.Count })
            .SingleAsync();
        runner.Check(anonymous is { Doubled: 51.00m, Customer: { Name: "Bob", City: "Berlin" }, LineCount: 2 } && anonymous.Id == largeId, "nested anonymous type with a navigation and a collection count");

        var summaries = await db.Customers
            .OrderBy(c => c.Name)
            .Select(c => new CustomerSummary(c.Id, c.Name, c.Orders.Count(), c.Orders.Sum(o => o.Total)))
            .ToListAsync();
        runner.Sequence(
            [new CustomerSummary(SampleData.Customer.Id, "Ada", 1, 99.90m), new CustomerSummary(bob, "Bob", 2, 35.50m), new CustomerSummary(SeedData.Cy.Id, "Cy", 1, 40.00m), new CustomerSummary(SeedData.Dee.Id, "Dee", 0, 0m)],
            summaries,
            "positional record constructor with collection aggregates");

        var spenders = await db.Customers
            .Select(c => new CustomerSummary(c.Id, c.Name, c.Orders.Count(), c.Orders.Sum(o => o.Total)))
            .Where(s => s.OrderCount > 1 && s.Name == "Bob")
            .ToListAsync();
        runner.Sequence([new CustomerSummary(bob, "Bob", 2, 35.50m)], spenders, "filter on the members of a positional record");

        var rows = await db.Orders
            .Where(o => o.Customer!.Name == "Bob")
            .OrderBy(o => o.Total)
            .Select(o => new OrderRow { Id = o.Id, Customer = o.Customer!.Name, Total = o.Total })
            .ToListAsync();
        runner.Sequence([(SeedData.BobSmall.Id, "Bob", 10.00m), (largeId, "Bob", 25.50m)], rows.Select(r => (r.Id, r.Customer, r.Total)), "member-init DTO");

        var labels = await db.Customers
            .OrderBy(c => c.Name)
            .Select(c => new { Size = c.Orders.Count() > 1 ? "repeat" : c.Orders.Any() ? "single" : "none", PostCode = c.Address.PostCode ?? "-" })
            .ToListAsync();
        runner.Sequence(["single 0150", "repeat -", "single 75001", "none -"], labels.Select(l => l.Size + " " + l.PostCode), "conditional and coalesce");

        var address = await db.Customers.Where(c => c.Id == bob).Select(c => c.Address).SingleAsync();
        runner.Equal(new Address("2 Elm St", "Berlin"), address, "complex type projection");

        var tuple = await db.Orders.Where(o => o.Id == largeId).Select(o => ValueTuple.Create(o.Id, o.CustomerId)).SingleAsync();
        runner.Equal((largeId, bob), tuple, "value tuple with a strongly typed id");

        var shouted = await db.Customers.AllowClientEvaluation().Where(c => c.Id == bob).Select(c => Shout(c.Name)).SingleAsync();
        runner.Equal("BOB!", shouted, "client evaluation in the final projection of a query that allows it");

#pragma warning disable EFM1012 // the build rejects this query; here the run time does
        _ = await runner.ThrowsAsync<InvalidOperationException>(() => db.Customers.Select(c => Shout(c.Name)).ToListAsync(), "client evaluation that is not allowed throws");
#pragma warning restore EFM1012
        var error = await runner.ThrowsAsync<InvalidOperationException>(() => db.Customers.Where(c => Shout(c.Name) == "BOB!").ToListAsync(), "client evaluation in Where throws");
        runner.Check(error?.Message.Contains("Shout", StringComparison.Ordinal) == true, "the translation error names the failing expression");
    }

    private static string Shout(string value) => value.ToUpperInvariant() + "!";
}

/// <summary>Ordering, paging, element operators, aggregates, Distinct, null semantics, TagWith (QRY-2, QRY-7, QRY-11, QRY-12).</summary>
internal sealed class OperatorSection : ISampleSection
{
    public string Name => "Ordering, paging, element operators and aggregates";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        var totals = db.Orders.OrderBy(o => o.CustomerId).ThenByDescending(o => o.Total).Select(o => o.Total);
        runner.Sequence([99.90m, 25.50m, 10.00m, 40.00m], await totals.ToListAsync(), "OrderBy (converted key) then ThenByDescending");
        runner.Sequence([25.50m, 10.00m], await totals.Skip(1).Take(2).ToListAsync(), "Skip/Take");
        runner.Sequence(["Dee", "Cy"], await db.Customers.OrderByDescending(c => c.Name).ThenBy(c => c.Id).Take(2).Select(c => c.Name).ToListAsync(), "OrderByDescending/ThenBy");
        runner.Equal(0, (await db.Orders.OrderBy(o => o.Id).Skip(100).ToListAsync()).Count, "paging past the end");

        runner.Equal("Ada", (await db.Customers.OrderBy(c => c.Name).FirstAsync()).Name, "FirstAsync");
        runner.Check(await db.Customers.FirstOrDefaultAsync(c => c.Name == "Nobody") is null, "FirstOrDefaultAsync miss");
        runner.Equal("Cy", (await db.Customers.SingleAsync(c => c.Address.City == "Paris")).Name, "SingleAsync");
        await runner.ThrowsAsync<InvalidOperationException>(() => db.Customers.SingleAsync(c => c.Address.City == "Oslo"), "SingleAsync with two matches throws");
        await runner.ThrowsAsync<InvalidOperationException>(() => db.Customers.FirstAsync(c => c.Name == "Nobody"), "FirstAsync with no match throws");
        runner.Check(await db.Customers.SingleOrDefaultAsync(c => c.Name == "Nobody") is null, "SingleOrDefaultAsync miss");
        runner.Equal("Dee", (await db.Customers.OrderBy(c => c.Name).LastAsync()).Name, "LastAsync");
        runner.Check(await db.Customers.OrderBy(c => c.Name).LastOrDefaultAsync(c => c.Name == "Nobody") is null, "LastOrDefaultAsync miss");

        runner.Check(await db.Orders.AnyAsync(o => o.Total > 50m), "AnyAsync");
        runner.Check(!await db.Orders.AllAsync(o => o.Total > 10m), "AllAsync");
        runner.Equal(4, await db.Orders.CountAsync(), "CountAsync");
        runner.Equal(2L, await db.Orders.LongCountAsync(o => o.Total < 30m), "LongCountAsync");
        runner.Equal(175.40m, await db.Orders.SumAsync(o => o.Total), "SumAsync");
        runner.Equal(10.00m, await db.Orders.MinAsync(o => o.Total), "MinAsync");
        runner.Equal(99.90m, await db.Orders.MaxAsync(o => o.Total), "MaxAsync");
        runner.Equal(43.85m, await db.Orders.AverageAsync(o => o.Total), "AverageAsync");
        runner.Equal(8, await db.OrderLines.SumAsync(l => l.Quantity), "SumAsync over int");
        runner.Equal(2.0, await db.OrderLines.AverageAsync(l => l.Quantity), "AverageAsync over int");
        runner.Equal(0m, await db.Orders.Where(o => o.Total < 0).SumAsync(o => o.Total), "Sum of an empty sequence");
        runner.Sequence(["Berlin", "Oslo", "Paris"], (await db.Customers.Select(c => c.Address.City).Distinct().ToListAsync()).Order(), "Distinct");

        // QRY-7: C# null semantics for a nullable column against a null variable and another column.
        string? none = null;
        runner.Sequence(["Bob", "Dee"], (await db.Customers.Where(c => c.Address.PostCode == none).Select(c => c.Name).ToListAsync()).Order(), "== null variable becomes IS NULL");
        runner.Sequence(["Ada", "Cy"], (await db.Customers.Where(c => c.Address.PostCode != none).Select(c => c.Name).ToListAsync()).Order(), "!= null variable becomes IS NOT NULL");
        runner.Equal(4, await db.Customers.CountAsync(c => c.Address.PostCode != c.Name), "nullable != non-null column keeps null rows");

        var tagged = db.Customers.TagWith("aot sample tag").Where(c => c.Name == "Bob");
        runner.Check(tagged.ToQueryString().Contains("-- aot sample tag", StringComparison.Ordinal), "TagWith adds a SQL comment");
        runner.Equal(1, (await tagged.ToListAsync()).Count, "tagged query runs");
    }
}

/// <summary>GroupBy with aggregate projections, HAVING, composite and navigation keys (QRY-2).</summary>
internal sealed class GroupBySection : ISampleSection
{
    public string Name => "GroupBy aggregates";

    public bool NeedsDatabase => true;

    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = AotJustification.ProjectionTrees)]
    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        var byCustomer = await db.Orders
            .GroupBy(o => o.CustomerId)
            .Select(g => new { g.Key, Count = g.Count(), Total = g.Sum(o => o.Total), Max = g.Max(o => o.Total), Average = g.Average(o => o.Total) })
            .OrderBy(x => x.Key)
            .ToListAsync();
        runner.Sequence(
            [(SampleData.Customer.Id, 1, 99.90m, 99.90m, 99.90m), (SeedData.Bob.Id, 2, 35.50m, 25.50m, 17.75m), (SeedData.Cy.Id, 1, 40.00m, 40.00m, 40.00m)],
            byCustomer.Select(g => (g.Key, g.Count, g.Total, g.Max, g.Average)),
            "group by a strongly typed id with Count/Sum/Max/Average");

        var having = await db.Orders.GroupBy(o => o.CustomerId).Where(g => g.Count() > 1).Select(g => g.Key).ToListAsync();
        runner.Sequence([SeedData.Bob.Id], having, "HAVING");

        var byName = await db.OrderLines
            .GroupBy(l => l.Order!.Customer!.Name)
            .Select(g => new { Name = g.Key, Quantity = g.Sum(l => l.Quantity), Value = g.Sum(l => l.Quantity * l.UnitPrice), Skus = g.Count() })
            .OrderBy(x => x.Name)
            .ToListAsync();
        runner.Sequence([("Bob", 4, 35.50m, 3), ("Cy", 4, 40.00m, 1)], byName.Select(g => (g.Name, g.Quantity, g.Value, g.Skus)), "group by a navigation key");

        var composite = await db.Customers
            .GroupBy(c => new { c.Address.City, HasPostCode = c.Address.PostCode != null })
            .Select(g => new { g.Key.City, g.Key.HasPostCode, Count = g.Count() })
            .ToListAsync();
        runner.Sequence(["Berlin False 1", "Oslo False 1", "Oslo True 1", "Paris True 1"], composite.Select(g => $"{g.City} {g.HasPostCode} {g.Count}").Order(), "composite key");
    }
}

/// <summary>Join, GroupJoin + SelectMany + DefaultIfEmpty, .NET 10 LeftJoin/RightJoin, SelectMany over navigations (QRY-2).</summary>
internal sealed class JoinSection : ISampleSection
{
    public string Name => "Joins (Join, GroupJoin, LeftJoin, RightJoin, SelectMany)";

    public bool NeedsDatabase => true;

    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = AotJustification.ProjectionTrees)]
    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        var inner = await db.Orders.Join(db.Customers, o => o.CustomerId, c => c.Id, (o, c) => new { c.Name, o.Total }).ToListAsync();
        runner.Sequence(["Ada 99.90", "Bob 10.00", "Bob 25.50", "Cy 40.00"], inner.Select(r => $"{r.Name} {r.Total}").Order(), "inner Join");

        var left = await db.Customers.LeftJoin(db.Orders, c => c.Id, o => o.CustomerId, (c, o) => new { c.Name, Total = o == null ? (decimal?)null : o.Total }).ToListAsync();
        runner.Check(left.Count == 5 && left.Single(r => r.Name == "Dee").Total is null, "LeftJoin keeps customers without orders");

        var right = await db.Orders.RightJoin(db.Customers, o => o.CustomerId, c => c.Id, (o, c) => new { c.Name, OrderId = o == null ? (int?)null : o.Id }).ToListAsync();
        runner.Check(right.Count == 5 && right.Single(r => r.Name == "Dee").OrderId is null, "RightJoin keeps customers without orders");

        var groupJoin = await (
            from c in db.Customers
            join o in db.Orders on c.Id equals o.CustomerId into orders
            from o in orders.DefaultIfEmpty()
            select new { c.Name, Total = o == null ? (decimal?)null : o.Total }).ToListAsync();
        runner.Check(groupJoin.Count == 5 && groupJoin.Count(r => r.Total is null) == 1, "GroupJoin + SelectMany + DefaultIfEmpty");

        var counts = await db.Customers.GroupJoin(db.Orders, c => c.Id, o => o.CustomerId, (c, orders) => new { c.Name, Count = orders.Count() }).OrderBy(x => x.Name).ToListAsync();
        runner.Sequence([1, 2, 1, 0], counts.Select(c => c.Count), "GroupJoin with an aggregate");

        var skus = await db.Customers.Where(c => c.Name == "Bob").SelectMany(c => c.Orders).SelectMany(o => o.Lines).Select(l => l.Sku).ToListAsync();
        runner.Sequence(["A-1", "B-1", "B-2"], skus.Order(), "SelectMany over collection navigations");

        var pairs = await db.Customers
            .SelectMany(c => c.Orders.Where(o => o.Total > 20m).DefaultIfEmpty(), (c, o) => new { c.Name, Total = o == null ? (decimal?)null : o.Total })
            .ToListAsync();
        runner.Sequence(["Ada 99.90", "Bob 25.50", "Cy 40.00", "Dee "], pairs.Select(p => $"{p.Name} {p.Total}").Order(), "SelectMany with DefaultIfEmpty and a result selector");
    }
}

/// <summary>Union, Concat, Intersect, Except and collection projections inside Select (QRY-3).</summary>
internal sealed class SetOperationSection : ISampleSection
{
    public string Name => "Set operations and collection projections";

    public bool NeedsDatabase => true;

    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = AotJustification.ProjectionTrees)]
    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        var oslo = db.Customers.Where(c => c.Address.City == "Oslo").Select(c => c.Name);
        var startsWithB = db.Customers.Where(c => c.Name.StartsWith("B") || c.Name == "Ada").Select(c => c.Name);
        runner.Sequence(["Ada", "Bob", "Dee"], (await oslo.Union(startsWithB).ToListAsync()).Order(), "Union");
        runner.Equal(4, await oslo.Concat(startsWithB).CountAsync(), "Concat keeps duplicates");
        runner.Sequence(["Ada"], await oslo.Intersect(startsWithB).ToListAsync(), "Intersect");
        runner.Sequence(["Dee"], await oslo.Except(startsWithB).ToListAsync(), "Except");

        var withOrders = await db.Customers.Select(c => c.Id).Intersect(db.Orders.Select(o => o.CustomerId)).CountAsync();
        runner.Equal(3, withOrders, "Intersect over converted keys");

        var entities = await db.Customers.Where(c => c.Name == "Ada").Union(db.Customers.Where(c => c.Name == "Dee")).OrderBy(c => c.Name).ToListAsync();
        runner.Sequence(["Ada", "Dee"], entities.Select(c => c.Name), "Union of entities");

        var flat = await db.Customers
            .OrderBy(c => c.Name)
            .Select(c => new { c.Name, Totals = c.Orders.OrderBy(o => o.Total).Select(o => o.Total).ToList() })
            .ToListAsync();
        runner.Sequence(["Ada:99.90", "Bob:10.00,25.50", "Cy:40.00", "Dee:"], flat.Select(c => c.Name + ":" + string.Join(",", c.Totals)), "collection projection, including an empty one");

        var nested = await db.Customers
            .OrderBy(c => c.Name)
            .Select(c => new { c.Name, Orders = c.Orders.OrderBy(o => o.Total).Select(o => new { o.Total, Skus = o.Lines.OrderBy(l => l.Sku).Select(l => l.Sku).ToList() }).ToList() })
            .ToListAsync();
        runner.Sequence(["Ada:99.90[]", "Bob:10.00[A-1]25.50[B-1,B-2]", "Cy:40.00[C-1]", "Dee:"],
            nested.Select(c => c.Name + ":" + string.Concat(c.Orders.Select(o => $"{o.Total}[{string.Join(",", o.Skus)}]"))),
            "nested collection projections, including empty ones");
    }
}

/// <summary>
/// Collection projections of value types (QRY-3): NativeAOT has no generic code for a value-type <c>List&lt;T&gt;</c>
/// unless it is compiled ahead of time, which the source generator arranges for the types it sees in queries (G-2).
/// </summary>
internal sealed class ValueTypeCollectionSection : ISampleSection
{
    public string Name => "Collections of enums, short, long? and DateOnly";

    public bool NeedsDatabase => true;

    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = AotJustification.ProjectionTrees)]
    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        var flags = await db.Folders
            .Where(f => f.Id == SeedData.Inbox.Id || f.Id == SeedData.Archive.Id)
            .OrderBy(f => f.Name)
            .Select(f => new { f.Name, Flags = f.Documents.OrderBy(d => d.Title).Select(d => d.Flags).ToList() })
            .ToListAsync();
        runner.Sequence(["Archive:Pinned, Shared", "Inbox:Pinned"], flags.Select(f => f.Name + ":" + string.Join(";", f.Flags)), "a list of an enum");

        var quantities = await db.Orders
            .Where(o => o.Lines.Any())
            .OrderBy(o => o.Total)
            .Select(o => new
            {
                o.Total,
                Small = o.Lines.OrderBy(l => l.Sku).Select(l => (short)l.Quantity).ToList(),
                Large = o.Lines.OrderBy(l => l.Sku).Select(l => l.Quantity > 1 ? (long?)l.Quantity : null).ToList(),
            })
            .AsSplitQuery()
            .ToListAsync();
        runner.Sequence(["10.00:1|null", "25.50:2,1|2,null", "40.00:4|4"],
            quantities.Select(o => $"{o.Total}:{string.Join(",", o.Small)}|{string.Join(",", o.Large.Select(v => v?.ToString() ?? "null"))}"),
            "lists of short and long? (split query)");

        var opened = await db.Customers
            .Where(c => c.Address.City == "Oslo")
            .OrderBy(c => c.Name)
            .Select(c => new { c.Name, Days = db.Warehouses.Where(w => w.Site.City == c.Address.City).Select(w => w.OpenedOn).ToHashSet() })
            .ToListAsync();
        runner.Sequence(["Ada:2020-04-01", "Dee:2020-04-01"], opened.Select(c => c.Name + ":" + string.Join(",", c.Days.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))), "a set of DateOnly");

        // ToArray (Q-14): filled as a list, copied to the array once the result is complete; the enum's registration covers both.
        var arrays = await db.Folders
            .Where(f => f.Id == SeedData.Inbox.Id || f.Id == SeedData.Archive.Id)
            .OrderBy(f => f.Name)
            .Select(f => new
            {
                f.Name,
                Flags = f.Documents.OrderBy(d => d.Title).Select(d => d.Flags).ToArray(),
                Titles = f.Documents.OrderBy(d => d.Title).Select(d => d.Title).ToArray(),
            })
            .ToListAsync();
        runner.Sequence(
            ["Archive:Pinned, Shared:1", "Inbox:Pinned:1"],
            arrays.Select(f => f.Name + ":" + string.Join(";", f.Flags) + ":" + f.Titles.Length),
            "arrays of an enum and of strings");
    }
}

/// <summary>Contains over local arrays, lists, empty and null-containing collections, converted values (QRY-9, VAL-5).</summary>
internal sealed class ContainsSection : ISampleSection
{
    public string Name => "Contains over local collections";

    public bool NeedsDatabase => true;

    [UnconditionalSuppressMessage("AOT", "IL3050:RequiresDynamicCode", Justification = AotJustification.ArrayLiteralTrees)]
    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        int[] ids = [SeedData.BobSmall.Id, SeedData.CyOrder.Id];
        List<int> list = [SeedData.BobLarge.Id];
        int[] empty = [];
        runner.Sequence([10.00m, 40.00m], (await db.Orders.Where(o => ids.Contains(o.Id)).Select(o => o.Total).ToListAsync()).Order(), "array Contains");
        runner.Sequence([25.50m], await db.Orders.Where(o => list.Contains(o.Id)).Select(o => o.Total).ToListAsync(), "List Contains");
        runner.Equal(3, await db.Orders.CountAsync(o => !list.Contains(o.Id)), "negated Contains");
        runner.Equal(0, await db.Orders.CountAsync(o => empty.Contains(o.Id)), "empty collection");
        runner.Equal(4, await db.Orders.CountAsync(o => !empty.Contains(o.Id)), "negated empty collection");

        string?[] postCodes = ["0150", null];
        runner.Sequence(["Ada", "Bob", "Dee"], (await db.Customers.Where(c => postCodes.Contains(c.Address.PostCode)).Select(c => c.Name).ToListAsync()).Order(), "a null element matches NULL rows");
        runner.Sequence(["Ada", "Cy", "Dee"], (await db.Customers.Where(c => new[] { "Oslo", "Paris" }.Contains(c.Address.City)).Select(c => c.Name).ToListAsync()).Order(), "inline array literal");

        List<CustomerId> customerIds = [SeedData.Bob.Id, SeedData.Cy.Id];
        runner.Sequence(["Bob", "Cy"], (await db.Customers.Where(c => customerIds.Contains(c.Id)).Select(c => c.Name).ToListAsync()).Order(), "strongly typed ids are converted");
        runner.Equal(3, await db.Orders.CountAsync(o => customerIds.Contains(o.CustomerId)), "strongly typed foreign keys");

        ProductStatus[] statuses = [ProductStatus.Active, ProductStatus.Retired];
        runner.Equal(1, await db.Products.CountAsync(p => statuses.Contains(p.Status)), "enum stored as text");

        var many = Enumerable.Range(1, 5000).ToList();
        runner.Equal(4, await db.Orders.CountAsync(o => many.Contains(o.Id)), "thousands of values");
        runner.Check(await db.Orders.Select(o => o.Id).ContainsAsync(SeedData.CyOrder.Id), "ContainsAsync");
    }
}

/// <summary>String, Math, date/time, Enum.HasFlag and MicroFunctions.Like translations (QRY-4).</summary>
internal sealed class TranslationSection : ISampleSection
{
    public string Name => "String, math, date and enum translations";

    public bool NeedsDatabase => true;

    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = AotJustification.ProjectionTrees)]
    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        var o = "o";
        runner.Sequence(["Bob"], await Names(db.Customers.Where(c => c.Name.Contains(o))), "string.Contains");
        runner.Sequence(["Dee"], await Names(db.Customers.Where(c => c.Name.StartsWith("D"))), "StartsWith");
        runner.Sequence(["Cy"], await Names(db.Customers.Where(c => c.Name.EndsWith("y"))), "EndsWith");
        runner.Sequence(["Bob", "Dee"], await Names(db.Customers.Where(c => string.IsNullOrEmpty(c.Address.PostCode))), "IsNullOrEmpty");
        runner.Sequence(["Bob", "Dee"], await Names(db.Customers.Where(c => string.IsNullOrWhiteSpace(c.Address.PostCode))), "IsNullOrWhiteSpace");
        runner.Sequence(["Dee"], await Names(db.Customers.Where(c => MicroFunctions.Like(c.Name, "%e%"))), "MicroFunctions.Like");
        runner.Sequence(["Ada", "Dee"], await Names(db.Customers.Where(c => c.Name.ToUpper() == "ADA" || c.Name.ToLower().Length == 3 && c.Name.Substring(1, 2) == "ee")), "ToUpper/ToLower/Length/Substring in a predicate");

        var bob = SeedData.Bob.Id;
        var strings = await db.Customers.Where(c => c.Id == bob).Select(c => new
        {
            Upper = c.Name.ToUpper(),
            Lower = c.Name.ToLower(),
            c.Name.Length,
            Sub = c.Address.Street.Substring(2, 3),
            Index = c.Address.Street.IndexOf("Elm"),
            Replaced = c.Address.Street.Replace("St", "Street"),
            Trimmed = ("  " + c.Name + " ").Trim(),
            Label = c.Name + " (" + c.Address.City + ")",
        }).SingleAsync();
        runner.Equal(("BOB", "bob", 3, "Elm", 2, "2 Elm Street", "Bob", "Bob (Berlin)"),
            (strings.Upper, strings.Lower, strings.Length, strings.Sub, strings.Index, strings.Replaced, strings.Trimmed, strings.Label), "string functions in a projection");

        var largeId = SeedData.BobLarge.Id;
        var math = await db.Orders.Where(x => x.Id == largeId).Select(x => new
        {
            Abs = Math.Abs(-x.Total),
            Round = Math.Round(x.Total * 1.01m, 1),
            Floor = Math.Floor(x.Total),
            Ceiling = Math.Ceiling(x.Total),
            Max = Math.Max(x.Total, 30m),
            Min = Math.Min(x.Total, 30m),
        }).SingleAsync();
        runner.Equal((25.50m, 25.8m, 25m, 26m, 30m, 25.50m), (math.Abs, math.Round, math.Floor, math.Ceiling, math.Max, math.Min), "Math functions");
        runner.Equal(1, await db.Orders.CountAsync(x => Math.Round(x.Total) == 100m), "Math.Round in a predicate");

        runner.Sequence([largeId], await db.Orders.Where(x => x.PlacedAt.Year == 2026 && x.PlacedAt.Month == 3).Select(x => x.Id).ToListAsync(), "DateTimeOffset Year/Month");
        var after = SeedData.Utc(2026, 1, 1);
        runner.Equal(1, await db.Orders.CountAsync(x => x.PlacedAt.AddDays(10) > after && x.PlacedAt < after), "DateTimeOffset.AddDays");
        var placed = await db.Orders.Where(x => x.Id == largeId).Select(x => new { x.PlacedAt.Day, x.PlacedAt.Hour, x.PlacedAt.Minute }).SingleAsync();
        runner.Equal((1, 8, 30), (placed.Day, placed.Hour, placed.Minute), "date parts in a projection");

        runner.Sequence(["Plan"], await db.Documents.Where(d => d.CreatedAt.Year == 2026 && d.CreatedAt.AddMonths(1).Month == 3).Select(d => d.Title).ToListAsync(), "DateTime Year and AddMonths");
        var cutoff = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        runner.Sequence(["Old memo"], await db.Documents.Where(d => d.CreatedAt < cutoff).Select(d => d.Title).ToListAsync(), "DateTime parameter");
        runner.Sequence(["North"], await db.Warehouses.Where(w => w.OpenedOn < new DateOnly(2022, 1, 1)).Select(w => w.Name).ToListAsync(), "DateOnly comparison");
        runner.Sequence(["South"], await db.Warehouses.Where(w => w.OpenedOn.Year == 2023 && w.OpenedOn.Month == 9).Select(w => w.Name).ToListAsync(), "DateOnly members");

        runner.Sequence(["Old memo", "Plan"], (await db.Documents.Where(d => d.Flags.HasFlag(DocumentFlags.Pinned)).Select(d => d.Title).ToListAsync()).Order(), "Enum.HasFlag");
        runner.Sequence(["Old memo"], await db.Documents.Where(d => (d.Flags & DocumentFlags.Shared) != 0).Select(d => d.Title).ToListAsync(), "flags bitwise and");
    }

    private static async Task<List<string>> Names(IQueryable<Customer> query) => (await query.Select(c => c.Name).ToListAsync()).Order().ToList();
}

/// <summary>Every async terminal operator, streaming with await foreach, sync enumeration, FindAsync, cancellation (QRY-5, QRY-6).</summary>
internal sealed class AsyncTerminalSection : ISampleSection
{
    public string Name => "Async terminals, streaming and FindAsync";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();
        using var cancellation = new CancellationTokenSource();
        var ct = cancellation.Token;

        var list = await db.Customers.OrderBy(c => c.Name).ToListAsync(ct);
        var array = await db.Customers.OrderBy(c => c.Name).Select(c => c.Id).ToArrayAsync(ct);
        var dictionary = await db.Customers.ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        runner.Equal(4, list.Count, "ToListAsync");
        runner.Sequence(list.Select(c => c.Id), array, "ToArrayAsync");
        runner.Equal("Cy", dictionary[SeedData.Cy.Id], "ToDictionaryAsync keyed by a strongly typed id");
        runner.Equal("Ada", (await db.Customers.OrderBy(c => c.Name).FirstAsync(ct)).Name, "FirstAsync(ct)");
        runner.Equal("Dee", (await db.Customers.OrderBy(c => c.Name).LastAsync(ct)).Name, "LastAsync(ct)");
        runner.Check(await db.Customers.AnyAsync(ct) && await db.Customers.AllAsync(c => c.Name.Length > 1, ct), "AnyAsync/AllAsync(ct)");
        runner.Equal(4L, await db.Customers.LongCountAsync(ct), "LongCountAsync(ct)");
        runner.Equal(40.00m, await db.Orders.Where(o => o.CustomerId == SeedData.Cy.Id).Select(o => o.Total).SumAsync(ct), "SumAsync over a projection");
        runner.Equal(10.00m, await db.Orders.Select(o => o.Total).MinAsync(ct), "MinAsync over a projection");
        runner.Equal("Dee", await db.Customers.Select(c => c.Name).MaxAsync(ct), "MaxAsync over strings");

        var streamed = new List<string>();
        await foreach (var customer in db.Customers.Where(c => c.Address.City == "Oslo").OrderBy(c => c.Name).AsAsyncEnumerable().WithCancellation(ct))
        {
            streamed.Add(customer.Name);
        }

        runner.Sequence(["Ada", "Dee"], streamed, "await foreach over AsAsyncEnumerable");

        var fromSet = 0;
        await foreach (var _ in db.Customers)
        {
            fromSet++;
        }

        runner.Equal(4, fromSet, "await foreach over the set itself");
        runner.Sequence(["Ada", "Bob", "Cy", "Dee"], db.Customers.OrderBy(c => c.Name).Select(c => c.Name).ToList(), "synchronous enumeration");
        runner.Equal(4, db.Customers.Count(), "synchronous Count");

        runner.Equal("Bob", (await db.Customers.FindAsync(SeedData.Bob.Id))?.Name, "FindAsync by a strongly typed key");
        runner.Equal("Cy", (await db.Customers.FindAsync([SeedData.Cy.Id], ct))?.Name, "FindAsync with a cancellation token");
        runner.Check(await db.Customers.FindAsync(new CustomerId(-1)) is null, "FindAsync miss");
        runner.Check(await db.Tags.FindAsync(SampleData.Tag.Id) is not null, "FindAsync by a Guid key");

        await cancellation.CancelAsync();
        await runner.ThrowsAsync<OperationCanceledException>(() => db.Customers.ToListAsync(ct), "a cancelled token is honored");
    }
}
