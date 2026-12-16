using System.Diagnostics.CodeAnalysis;
using Npgsql;
using Rarugitu.EfMicro.AotSample.Model;

namespace Rarugitu.EfMicro.AotSample;

/// <summary>UpdateAsync (full and partial), DeleteAsync, the 0-row rule and shallow writes (WRT-3, WRT-4, WRT-6, WRT-9).</summary>
internal sealed class UpdateDeleteSection : ISampleSection
{
    public string Name => "UpdateAsync (full + partial) and DeleteAsync";

    public bool NeedsDatabase => true;

    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode", Justification = AotJustification.ProjectionTrees)]
    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        // Full update: every mapped, non-generated column.
        var line = await db.OrderLines.SingleAsync(l => l.Sku == "A-1");
        line.Quantity = 3;
        line.UnitPrice = 9.99m;
        await db.OrderLines.UpdateAsync(line);
        var stored = await db.OrderLines.SingleAsync(l => l.Id == line.Id);
        runner.Equal((3, 9.99m), (stored.Quantity, stored.UnitPrice), "full UpdateAsync");

        // Partial updates: only the selected columns are written.
        line.Quantity = 5;
        line.UnitPrice = 1m;
        line.Sku = "A-1-renamed";
        await db.OrderLines.UpdateAsync(line, l => new { l.Quantity });
        stored = await db.OrderLines.SingleAsync(l => l.Id == line.Id);
        runner.Equal((5, 9.99m, "A-1"), (stored.Quantity, stored.UnitPrice, stored.Sku), "partial UpdateAsync with an anonymous type");
        await db.OrderLines.UpdateAsync(line, l => l.UnitPrice);
        runner.Equal(1m, (await db.OrderLines.SingleAsync(l => l.Id == line.Id)).UnitPrice, "partial UpdateAsync with a single member");

        // Partial update of a complex member and of a whole complex property on an entity with an xmin token.
        var dee = await db.Customers.SingleAsync(c => c.Id == SeedData.Dee.Id);
        var version = dee.Version;
        dee.Address = dee.Address with { City = "Bergen", PostCode = "5003" };
        dee.Name = "not written";
        await db.Customers.UpdateAsync(dee, c => c.Address.City);
        var deeStored = await db.Customers.SingleAsync(c => c.Id == SeedData.Dee.Id);
        runner.Check(deeStored is { Name: "Dee", Address: { City: "Bergen", PostCode: null } }, "partial UpdateAsync of a complex member");
        runner.Check(dee.Version != version && dee.Version == deeStored.Version, "the new row version is read back");
        await db.Customers.UpdateAsync(dee, c => c.Address);
        runner.Equal("5003", (await db.Customers.SingleAsync(c => c.Id == SeedData.Dee.Id)).Address.PostCode, "partial UpdateAsync of a whole complex property");

        // Shallow writes (WRT-6): navigations are ignored.
        var order = new Order { CustomerId = SeedData.Dee.Id, Total = 1m, PlacedAt = DateTimeOffset.UtcNow, Lines = [new OrderLine { Sku = "IGNORED", Quantity = 1 }] };
        await db.Orders.InsertAsync(order);
        runner.Equal(0, await db.OrderLines.CountAsync(l => l.Sku == "IGNORED"), "InsertAsync ignores collection navigations");

        // DeleteAsync, and the 0-row rule for a missing row.
        await db.Orders.DeleteAsync(order);
        runner.Check(await db.Orders.FindAsync(order.Id) is null, "DeleteAsync");
        var error = await runner.ThrowsAsync<MicroConcurrencyException>(() => db.Orders.DeleteAsync(order), "DeleteAsync of a missing row throws");
        runner.Check(error?.EntityType == typeof(Order) && error.KeyValues.SequenceEqual([(object?)order.Id]), "the exception names the entity type and key");
        await runner.ThrowsAsync<MicroConcurrencyException>(() => db.Orders.UpdateAsync(order), "UpdateAsync of a missing row throws");

        // Keyless types are read-only (MAP-8).
        var total = await db.CustomerTotals.FirstAsync();
        await runner.ThrowsAsync<InvalidOperationException>(() => db.CustomerTotals.UpdateAsync(total), "keyless types reject writes");
    }
}

/// <summary>PostgreSQL xmin row versions and application-managed version counters (CON-1..CON-3).</summary>
internal sealed class ConcurrencySection : ISampleSection
{
    public string Name => "Optimistic concurrency (xmin + version counter)";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        // CON-1: xmin.
        var first = await db.Customers.SingleAsync(c => c.Id == SeedData.Cy.Id);
        var second = await db.Customers.SingleAsync(c => c.Id == SeedData.Cy.Id);
        first.Name = "Cy (edited)";
        await db.Customers.UpdateAsync(first);
        runner.Check(first.Version != second.Version, "UpdateAsync reads the new xmin back");
        second.Name = "Cy (stale)";
        var conflict = await runner.ThrowsAsync<MicroConcurrencyException>(() => db.Customers.UpdateAsync(second), "a stale xmin fails the update");
        runner.Check(conflict?.EntityType == typeof(Customer) && conflict.KeyValues.SequenceEqual([(object?)SeedData.Cy.Id]), "the exception carries entity type and strongly typed key");
        await runner.ThrowsAsync<MicroConcurrencyException>(() => db.Customers.DeleteAsync(second), "a stale xmin fails the delete");
        runner.Equal("Cy (edited)", (await db.Customers.SingleAsync(c => c.Id == SeedData.Cy.Id)).Name, "the first writer wins");
        first.Name = "Cy";
        await db.Customers.UpdateAsync(first);

        // CON-2: version counter checked and incremented in the same statement.
        var account = await db.Accounts.SingleAsync(a => a.Id == SeedData.BobAccount.Id);
        var stale = await db.Accounts.SingleAsync(a => a.Id == SeedData.BobAccount.Id);
        account.Balance += 25m;
        await db.Accounts.UpdateAsync(account);
        runner.Equal(1, account.Version, "the entity's counter is incremented");
        var reloaded = await db.Accounts.SingleAsync(a => a.Id == account.Id);
        runner.Equal((1, 75m), (reloaded.Version, reloaded.Balance), "the stored counter is incremented");
        stale.Balance = 0m;
        await runner.ThrowsAsync<MicroConcurrencyException>(() => db.Accounts.UpdateAsync(stale), "a stale counter fails the update");
        await runner.ThrowsAsync<MicroConcurrencyException>(() => db.Accounts.UpdateAsync(stale, a => a.Balance), "a stale counter fails a partial update");
        await runner.ThrowsAsync<MicroConcurrencyException>(() => db.Accounts.DeleteAsync(stale), "a stale counter fails the delete");
        await db.Accounts.UpdateAsync(account, a => a.Balance);
        runner.Equal(2, account.Version, "a partial update increments the counter too");
        await db.Accounts.DeleteAsync(account);
        runner.Equal(0, await db.Accounts.CountAsync(a => a.Id == account.Id), "delete with the current counter");
    }
}

/// <summary>ExecuteUpdateAsync / ExecuteDeleteAsync with values, expressions, captured variables and navigations (WRT-5).</summary>
internal sealed class BulkSection : ISampleSection
{
    public string Name => "ExecuteUpdateAsync / ExecuteDeleteAsync";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();
        var bob = SeedData.Bob.Id;
        var bonus = 1m;

        var affected = await db.Orders.Where(o => o.CustomerId == bob).ExecuteUpdateAsync(s => s.SetProperty(o => o.Total, o => o.Total + bonus));
        runner.Equal(2, affected, "ExecuteUpdateAsync returns the affected row count");
        runner.Sequence([11.00m, 26.50m], await db.Orders.Where(o => o.CustomerId == bob).OrderBy(o => o.Total).Select(o => o.Total).ToListAsync(), "expression setter with a captured variable");

        var placed = SeedData.Utc(2026, 6, 1);
        affected = await db.Orders.Where(o => o.Customer!.Name == "Bob").ExecuteUpdateAsync(s => s.SetProperty(o => o.PlacedAt, placed).SetProperty(o => o.Total, o => o.Total - 1m));
        runner.Equal(2, affected, "navigation in the filter, two setters");
        runner.Equal(2, await db.Orders.CountAsync(o => o.PlacedAt == placed && o.CustomerId == bob), "value setter");

        affected = await db.Products.ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, ProductStatus.Retired));
        runner.Equal(1, affected, "enum-as-string setter");
        runner.Equal(1, await db.Products.CountAsync(p => p.Status == ProductStatus.Retired), "converted value written");
        await db.Products.ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, ProductStatus.Active));

        affected = await db.Customers.Where(c => c.Name == "Ada").ExecuteUpdateAsync(s => s.SetProperty(c => c.Address.PostCode, (string?)null));
        runner.Equal(1, affected, "complex member setter to null");
        runner.Check((await db.Customers.SingleAsync(c => c.Name == "Ada")).Address.PostCode is null, "complex member set to null");

        runner.Equal(0, await db.Orders.Where(o => o.Total < 0).ExecuteUpdateAsync(s => s.SetProperty(o => o.Total, 0m)), "nothing matches: 0");

        runner.Equal(1, await db.OrderLines.Where(l => l.Sku == "B-2").ExecuteDeleteAsync(), "ExecuteDeleteAsync");
        runner.Equal(0, await db.OrderLines.CountAsync(l => l.Sku == "B-2"), "row deleted");
        runner.Equal(1, await db.OrderLines.Where(l => l.Order!.Customer!.Name == "Cy").ExecuteDeleteAsync(), "ExecuteDeleteAsync with navigations");

        // Filters apply to bulk deletes; lift SoftDelete by name to purge (FLT-2, FLT-4).
        runner.Equal(0, await db.Documents.Where(d => d.IsDeleted).ExecuteDeleteAsync(), "soft-deleted rows are filtered out of ExecuteDelete");
        runner.Equal(1, await db.Documents.IgnoreQueryFilters([SampleContext.SoftDelete]).Where(d => d.IsDeleted).ExecuteDeleteAsync(), "purge with IgnoreQueryFilters(\"SoftDelete\")");
        runner.Equal(3, await db.Documents.IgnoreQueryFilters().CountAsync(), "the other rows are kept");
    }
}

/// <summary>Nested and optional complex types in queries, materialization and writes (VAL-1, VAL-2).</summary>
internal sealed class NestedComplexTypeSection : ISampleSection
{
    public string Name => "Nested and optional complex types";

    public bool NeedsDatabase => true;

    public async Task RunAsync(SampleRunner runner)
    {
        await using var db = runner.CreateContext();

        var north = await db.Warehouses.SingleAsync(w => w.Site.Location.Lat > 50);
        runner.Check(north.Name == "North" && north.Site == new Site("Oslo", new GeoPoint(59.91, 10.75)), "nested struct inside a record complex type");
        runner.Equal(new Contact("Ivy", "555-1"), north.Manager, "optional complex type with a value");
        var south = await db.Warehouses.SingleAsync(w => w.Manager == null);
        runner.Check(south.Name == "South" && south.Manager is null, "optional complex type is null when all its columns are");
        runner.Sequence(["North"], await db.Warehouses.Where(w => w.Manager != null && w.Manager.Name == "Ivy").Select(w => w.Name).ToListAsync(), "optional complex members in predicates");
        runner.Sequence([new GeoPoint(41.9, 12.5)], await db.Warehouses.Where(w => w.Site.City == "Rome").Select(w => w.Site.Location).ToListAsync(), "nested complex projection");
        var site = new Site("Oslo", new GeoPoint(59.91, 10.75));
        runner.Equal(1, await db.Warehouses.CountAsync(w => w.Site == site), "complex type equality");

        south.Manager = new Contact("Max", "555-2");
        south.Site = south.Site with { Location = new GeoPoint(41.89, 12.49) };
        await db.Warehouses.UpdateAsync(south);
        var stored = await db.Warehouses.SingleAsync(w => w.Id == south.Id);
        runner.Check(stored.Manager == new Contact("Max", "555-2") && stored.Site.Location == new GeoPoint(41.89, 12.49), "UpdateAsync writes nested and optional complex types");

        north.Manager = null;
        await db.Warehouses.UpdateAsync(north, w => w.Manager);
        runner.Check((await db.Warehouses.SingleAsync(w => w.Id == north.Id)).Manager is null, "an optional complex type is cleared");

        await using (var connection = new NpgsqlConnection(runner.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT site_location_lat FROM aot_sample.warehouses WHERE id = $1", connection);
            command.Parameters.Add(new NpgsqlParameter { Value = south.Id });
            runner.Equal(41.89, (double?)await command.ExecuteScalarAsync(), "nested column naming (site_location_lat)");
        }
    }
}
