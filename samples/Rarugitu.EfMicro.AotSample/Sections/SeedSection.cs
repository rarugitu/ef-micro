using Rarugitu.EfMicro.AotSample.Model;

namespace Rarugitu.EfMicro.AotSample;

/// <summary>
/// Rows inserted by <see cref="InsertRangeSection"/> for the query, relationship, filter and write sections.
/// Customers: Ada (Oslo, 1 order of 99.90, no lines), Bob (Berlin, orders 10.00 and 25.50 with 3 lines), Cy (Paris, 1 order
/// of 40.00 with 1 line), Dee (Oslo, no orders). Documents (tenant 1 unless noted): Plan (Inbox), Budget (Inbox, deleted),
/// Secret (Inbox, tenant 2), Old memo (Archive).
/// </summary>
internal static class SeedData
{
    public static Customer Bob { get; set; } = null!;

    public static Customer Cy { get; set; } = null!;

    public static Customer Dee { get; set; } = null!;

    public static Order BobSmall { get; set; } = null!;

    public static Order BobLarge { get; set; } = null!;

    public static Order CyOrder { get; set; } = null!;

    public static Folder Inbox { get; set; } = null!;

    public static Folder Archive { get; set; } = null!;

    public static Document Plan { get; set; } = null!;

    public static Document Budget { get; set; } = null!;

    public static Document Secret { get; set; } = null!;

    public static Document OldMemo { get; set; } = null!;

    public static Account AdaAccount { get; set; } = null!;

    public static Account BobAccount { get; set; } = null!;

    public static Warehouse North { get; set; } = null!;

    public static Warehouse South { get; set; } = null!;

    public static DateTimeOffset Utc(int year, int month, int day, int hour = 0, int minute = 0) => new(year, month, day, hour, minute, 0, TimeSpan.Zero);
}

/// <summary>InsertRangeAsync: batches, generated values read back, client Guid keys, atomic failure (WRT-2, TX-1, FLT-6).</summary>
internal sealed class InsertRangeSection : ISampleSection
{
    public string Name => "InsertRangeAsync";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        Customer[] customers =
        [
            new() { Name = "Bob", Address = new Address("2 Elm St", "Berlin") },
            new() { Name = "Cy", Address = new Address("3 Rue Haute", "Paris") { PostCode = "75001" } },
            new() { Name = "Dee", Address = new Address("4 Fjord Vei", "Oslo") },
        ];
        await db.Customers.InsertRangeAsync(customers);
        runner.Check(customers.All(c => c.Id.Value > 0) && customers.Select(c => c.Id).Distinct().Count() == 3, "identities read back through the strongly typed id converter");
        runner.Check(customers.All(c => SampleDatabase.RowVersion(c) is not null), "row versions read back");
        (SeedData.Bob, SeedData.Cy, SeedData.Dee) = (customers[0], customers[1], customers[2]);

        Order[] orders =
        [
            new() { CustomerId = SeedData.Bob.Id, Total = 10.00m, PlacedAt = SeedData.Utc(2026, 1, 15, 10) },
            new() { CustomerId = SeedData.Bob.Id, Total = 25.50m, PlacedAt = SeedData.Utc(2026, 3, 1, 8, 30) },
            new() { CustomerId = SeedData.Cy.Id, Total = 40.00m, PlacedAt = SeedData.Utc(2025, 12, 24, 18) },
        ];
        await db.Orders.InsertRangeAsync(orders);
        (SeedData.BobSmall, SeedData.BobLarge, SeedData.CyOrder) = (orders[0], orders[1], orders[2]);
        runner.Check(orders.All(o => o.Id > 0), "order identities");

        OrderLine[] lines =
        [
            new() { OrderId = SeedData.BobSmall.Id, Sku = "A-1", Quantity = 1, UnitPrice = 10.00m },
            new() { OrderId = SeedData.BobLarge.Id, Sku = "B-1", Quantity = 2, UnitPrice = 10.00m },
            new() { OrderId = SeedData.BobLarge.Id, Sku = "B-2", Quantity = 1, UnitPrice = 5.50m },
            new() { OrderId = SeedData.CyOrder.Id, Sku = "C-1", Quantity = 4, UnitPrice = 10.00m },
        ];
        await db.OrderLines.InsertRangeAsync(lines);
        runner.Check(lines.Select(l => l.Id).Distinct().Count() == 4 && lines.All(l => l.Id > 0), "line identities");

        // More rows than one batch holds, with client-generated Guid keys (MAP-10): version 7 on PostgreSQL,
        // SQL Server-ordered on SQL Server, where they sort in insertion order.
        var bulk = Enumerable.Range(1, 1200).Select(i => new Tag(Guid.Empty, $"bulk-{i:D4}")).ToList();
        await db.Tags.InsertRangeAsync(bulk);
        runner.Check(bulk.All(t => SampleDatabase.IsGeneratedGuidKey(t.Id)) && bulk.Select(t => t.Id).Distinct().Count() == 1200, "client-generated Guid keys for every row");
        if (SampleDatabase.IsSqlServer)
        {
            runner.Check(SampleDatabase.InSqlServerOrder(bulk.Select(t => t.Id).ToList()), "Guid keys sort in insertion order in SQL Server");
        }
        runner.Equal(1200, await db.Tags.CountAsync(t => t.Label.StartsWith("bulk-")), "every batch was written");

        // Atomic as a whole (TX-1): a duplicate key in the last row undoes the rows before it.
        var duplicate = Guid.CreateVersion7();
        Tag[] failing = [new(Guid.CreateVersion7(), "atomic-1"), new(duplicate, "atomic-2"), new(duplicate, "atomic-3")];
        var error = await runner.ThrowsAsync<MicroUpdateException>(() => db.Tags.InsertRangeAsync(failing), "a constraint violation is wrapped in MicroUpdateException");
        runner.Check(SampleDatabase.IsProviderError(error?.InnerException), "the provider exception is the inner exception");
        runner.Equal(0, await db.Tags.CountAsync(t => t.Label.StartsWith("atomic-")), "a failed InsertRangeAsync leaves no rows");

        Folder[] folders = [new() { Name = "Inbox" }, new() { Name = "Archive" }];
        await db.Folders.InsertRangeAsync(folders);
        (SeedData.Inbox, SeedData.Archive) = (folders[0], folders[1]);

        // FLT-6: inserts are never constrained by filters; this tenant 1 context inserts a tenant 2 row.
        Document[] documents =
        [
            new() { FolderId = SeedData.Inbox.Id, Title = "Plan", TenantId = 1, Flags = DocumentFlags.Pinned, CreatedAt = new DateTime(2026, 2, 10, 9, 0, 0, DateTimeKind.Utc) },
            new() { FolderId = SeedData.Inbox.Id, Title = "Budget", TenantId = 1, IsDeleted = true, CreatedAt = new DateTime(2025, 11, 3, 0, 0, 0, DateTimeKind.Utc) },
            new() { FolderId = SeedData.Inbox.Id, Title = "Secret", TenantId = 2, Flags = DocumentFlags.Shared, CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            new() { FolderId = SeedData.Archive.Id, Title = "Old memo", TenantId = 1, Flags = DocumentFlags.Pinned | DocumentFlags.Shared, CreatedAt = new DateTime(2024, 5, 1, 12, 0, 0, DateTimeKind.Utc) },
        ];
        await db.Documents.InsertRangeAsync(documents);
        (SeedData.Plan, SeedData.Budget, SeedData.Secret, SeedData.OldMemo) = (documents[0], documents[1], documents[2], documents[3]);
        runner.Equal(4, await db.Documents.IgnoreQueryFilters().CountAsync(d => d.FolderId == SeedData.Inbox.Id || d.FolderId == SeedData.Archive.Id), "filters do not constrain inserts");

        Account[] accounts = [new() { Owner = "Ada", Balance = 100m, Version = 1 }, new() { Owner = "Bob", Balance = 50m }];
        await db.Accounts.InsertRangeAsync(accounts);
        (SeedData.AdaAccount, SeedData.BobAccount) = (accounts[0], accounts[1]);
        runner.Equal(1, (await db.Accounts.SingleAsync(a => a.Owner == "Ada")).Version, "inserts store version counters as given");

        Warehouse[] warehouses =
        [
            new() { Name = "North", Site = new Site("Oslo", new GeoPoint(59.91, 10.75)), Manager = new Contact("Ivy", "555-1"), OpenedOn = new DateOnly(2020, 4, 1) },
            new() { Name = "South", Site = new Site("Rome", new GeoPoint(41.9, 12.5)), OpenedOn = new DateOnly(2023, 9, 15) },
        ];
        await db.Warehouses.InsertRangeAsync(warehouses);
        (SeedData.North, SeedData.South) = (warehouses[0], warehouses[1]);
        runner.Check(warehouses.All(w => w.Id > 0), "warehouse identities");
    }
}
