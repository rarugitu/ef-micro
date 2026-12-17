using System.Globalization;
using Rarugitu.EfMicro.IntegrationTests.Infrastructure;
using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

/// <summary>WRT: writing data. Every test writes its own rows, marked with a unique Name/Batch.</summary>
public abstract class WrtSpecTests(SpecFixture fixture) : SpecTestBase(fixture)
{
    private static string Lit(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);

    private Task<int> InsertPlainRowRawAsync(string name, string? notes, int counter)
        => Fixture.InsertRawAsync("PlainRows", new Dictionary<string, string> { ["Name"] = Lit(name), ["Notes"] = notes is null ? "NULL" : Lit(notes), ["Counter"] = Num(counter) }, Ct);

    private async Task<(string? Name, string? Notes, int Counter)?> RawPlainRowAsync(int id)
    {
        await using var connection = Fixture.CreateConnection();
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Fixture.Q("Name")}, {Fixture.Q("Notes")}, {Fixture.Q("Counter")} FROM {Fixture.Q("PlainRows")} WHERE {Fixture.Q("Id")} = {id}";
        await using var reader = await command.ExecuteReaderAsync(Ct);
        if (!await reader.ReadAsync(Ct))
        {
            return null;
        }

        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2));
    }

    private Task<long> CountWhereAsync(string table, string column, string literal)
        => Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q(table)} WHERE {Fixture.Q(column)} = {literal}", Ct);

    // ------------------------------------------------------------------ WRT-1

    [Fact]
    [Trait("Requirement", "WRT-1")]
    [Trait("Requirement", "MAP-10")]
    public async Task InsertAsync_reads_back_identity_defaults_computed_values_and_row_version()
    {
        await using var db = Fixture.Write();
        var gadget = new Gadget { Name = "widget", Batch = Unique("ins"), Price = 12.50m, Quantity = 4, Notes = "n" };

        await db.Gadgets.InsertAsync(gadget, Ct);

        Assert.True(gadget.Id > 0);
        Assert.Equal("new", gadget.Status);
        Assert.Equal(50.00m, gadget.TotalValue);
        Assert.InRange(gadget.CreatedAt, DateTime.UtcNow.AddMinutes(-10), DateTime.UtcNow.AddMinutes(10));
        if (db.IsSqlServer)
        {
            Assert.Equal(8, gadget.RowVersion?.Length);
        }
        else
        {
            Assert.NotEqual(0u, gadget.Xmin);
        }

        var stored = await db.Gadgets.SingleAsync(g => g.Id == gadget.Id, Ct);
        Assert.Equal((gadget.Batch, 12.50m, 4, "new", 50.00m, "n"), (stored.Batch, stored.Price, stored.Quantity, stored.Status, stored.TotalValue, stored.Notes));
    }

    [Fact]
    [Trait("Requirement", "WRT-1")]
    public async Task InsertAsync_writes_every_column_including_nulls()
    {
        await using var db = Fixture.Write();
        var row = new PlainRow { Name = Unique("plain"), Notes = null, Counter = -3 };

        await db.PlainRows.InsertAsync(row, Ct);

        Assert.True(row.Id > 0);
        Assert.Equal((row.Name, (string?)null, -3), await RawPlainRowAsync(row.Id));
    }

    [Fact]
    [Trait("Requirement", "WRT-1")]
    public async Task Consecutive_inserts_get_increasing_identities()
    {
        await using var db = Fixture.Write();
        var first = new PlainRow { Name = Unique("seq"), Counter = 1 };
        var second = new PlainRow { Name = Unique("seq"), Counter = 2 };

        await db.PlainRows.InsertAsync(first, Ct);
        await db.PlainRows.InsertAsync(second, Ct);

        Assert.True(second.Id > first.Id);
    }

    [Fact]
    [Trait("Requirement", "WRT-1")]
    public async Task InsertAsync_with_a_null_entity_throws_ArgumentNullException()
    {
        await using var db = Fixture.Write();

        await Assert.ThrowsAsync<ArgumentNullException>(() => db.PlainRows.InsertAsync(null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => db.PlainRows.UpdateAsync(null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => db.PlainRows.DeleteAsync(null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => db.PlainRows.InsertRangeAsync(null!, Ct));
    }

    [Fact]
    [Trait("Requirement", "WRT-1")]
    [Trait("Requirement", "MAP-10")]
    public async Task Client_generated_guid_keys_are_generated_per_provider_and_explicit_keys_are_kept()
    {
        await using var db = Fixture.Write();
        var generated = new GuidThing { Name = Unique("guid") };
        var explicitId = Guid.NewGuid();
        var preset = new GuidThing { Id = explicitId, Name = Unique("guid") };

        await db.GuidThings.InsertAsync(generated, Ct);
        await db.GuidThings.InsertAsync(preset, Ct);

        GeneratedGuids.AssertGenerated(Fixture.IsSqlServer, generated.Id);
        Assert.Equal(explicitId, preset.Id);
        Assert.Equal(generated.Name, (await db.GuidThings.SingleAsync(g => g.Id == generated.Id, Ct)).Name);
        Assert.Equal(preset.Name, (await db.GuidThings.SingleAsync(g => g.Id == explicitId, Ct)).Name);
    }

    // ------------------------------------------------------------------ WRT-2

    [Fact]
    [Trait("Requirement", "WRT-2")]
    public async Task InsertRangeAsync_of_2500_rows_assigns_ids_in_order_and_batches()
    {
        var (factory, logs) = CaptureLogs();
        using var _ = factory;
        await using var db = Fixture.Write(o => o.UseLoggerFactory(factory));
        var batch = Unique("bulk");
        var rows = Enumerable.Range(0, 2500).Select(i => new BulkRow { Batch = batch, Seq = i, Payload = i % 3 == 0 ? null : "p" + i }).ToList();

        await db.BulkRows.InsertRangeAsync(rows, Ct);

        Assert.All(rows, r => Assert.True(r.Id > 0));
        Assert.True(rows.Zip(rows.Skip(1)).All(p => p.First.Id < p.Second.Id), "Ids must be assigned in list order.");
        Assert.Equal(2500, rows.Select(r => r.Id).Distinct().Count());
        var stored = (await db.BulkRows.Where(r => r.Batch == batch).ToListAsync(Ct)).ToDictionary(r => r.Id);
        Assert.Equal(2500, stored.Count);
        Assert.All(rows, r => Assert.Equal((r.Seq, r.Payload), (stored[r.Id].Seq, stored[r.Id].Payload)));
        Assert.True(logs.Messages.Count(m => m.Message.Contains("INSERT", StringComparison.OrdinalIgnoreCase)) <= 100, "2,500 rows should go out in batched statements, not one command per row.");
    }

    [Fact]
    [Trait("Requirement", "WRT-2")]
    [Trait("Requirement", "TX-1")]
    public async Task InsertRangeAsync_is_atomic_as_a_whole()
    {
        await using var db = Fixture.Write();
        var batch = Unique("atomic");
        var rows = Enumerable.Range(0, 2000).Select(i => new BulkRow { Batch = batch, Seq = i }).ToList();
        rows.Add(new BulkRow { Batch = batch, Seq = 5 }); // violates UNIQUE (Batch, Seq) at the very end

        await ThrowsSpecAsync(() => db.BulkRows.InsertRangeAsync(rows, Ct));

        Assert.Equal(0L, await CountWhereAsync("BulkRows", "Batch", Lit(batch)));
    }

    [Fact]
    [Trait("Requirement", "WRT-2")]
    public async Task InsertRangeAsync_writes_generated_values_back_to_every_entity()
    {
        await using var db = Fixture.Write();
        var batch = Unique("gen");
        var gadgets = Enumerable.Range(1, 60).Select(i => new Gadget { Name = "g" + i, Batch = batch, Price = i, Quantity = 2 }).ToList();
        var things = Enumerable.Range(1, 60).Select(i => new GuidThing { Name = batch + i }).ToList();

        await db.Gadgets.InsertRangeAsync(gadgets, Ct);
        await db.GuidThings.InsertRangeAsync(things, Ct);

        Assert.All(gadgets, g => Assert.Equal(("new", g.Price * 2), (g.Status, g.TotalValue)));
        Assert.Equal(60, gadgets.Select(g => g.Id).Distinct().Count());
        Assert.All(things, t => GeneratedGuids.AssertGenerated(Fixture.IsSqlServer, t.Id));
        Assert.Equal(60, things.Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    [Trait("Requirement", "WRT-2")]
    public async Task InsertRangeAsync_with_no_entities_does_nothing()
    {
        await using var db = Fixture.Write();

        await db.BulkRows.InsertRangeAsync([], Ct);
        await db.BulkRows.InsertRangeAsync(Enumerable.Empty<BulkRow>(), Ct);
    }

    // ------------------------------------------------------------------ WRT-3

    [Fact]
    [Trait("Requirement", "WRT-3")]
    public async Task UpdateAsync_writes_every_column_and_overwrites_concurrent_changes()
    {
        var id = await InsertPlainRowRawAsync(Unique("upd"), "original notes", 1);
        await using var db = Fixture.Write();
        var stale = await db.PlainRows.SingleAsync(r => r.Id == id, Ct);
        await Fixture.ExecuteAsync($"UPDATE {Fixture.Q("PlainRows")} SET {Fixture.Q("Notes")} = 'changed by someone else' WHERE {Fixture.Q("Id")} = {id}", Ct);

        stale.Counter = 2;
        await db.PlainRows.UpdateAsync(stale, Ct);

        // Without a concurrency token the stale Notes value wins (PRD §11: UpdateAsync writes all columns).
        Assert.Equal((stale.Name, "original notes", 2), await RawPlainRowAsync(id));
    }

    [Fact]
    [Trait("Requirement", "WRT-3")]
    public async Task UpdateAsync_can_set_a_column_to_null()
    {
        var id = await InsertPlainRowRawAsync(Unique("null"), "has notes", 1);
        await using var db = Fixture.Write();
        var row = await db.PlainRows.SingleAsync(r => r.Id == id, Ct);

        row.Notes = null;
        await db.PlainRows.UpdateAsync(row, Ct);

        Assert.Null((await RawPlainRowAsync(id))?.Notes);
    }

    [Fact]
    [Trait("Requirement", "WRT-3")]
    public async Task UpdateAsync_skips_generated_columns_and_the_database_recomputes_them()
    {
        await using var db = Fixture.Write();
        var gadget = new Gadget { Name = "calc", Batch = Unique("calc"), Price = 10m, Quantity = 1 };
        await db.Gadgets.InsertAsync(gadget, Ct);

        gadget.Quantity = 3;
        gadget.TotalValue = 999m; // a computed column: must not be written
        await db.Gadgets.UpdateAsync(gadget, Ct);

        Assert.Equal(30.00m, Convert.ToDecimal(await Fixture.ScalarAsync($"SELECT {Fixture.Q("TotalValue")} FROM {Fixture.Q("Gadgets")} WHERE {Fixture.Q("Id")} = {gadget.Id}", Ct), CultureInfo.InvariantCulture));
    }

    [Fact]
    [Trait("Requirement", "WRT-3")]
    [Trait("Requirement", "CON-3")]
    public async Task UpdateAsync_of_a_missing_row_throws_MicroConcurrencyException_with_type_and_key()
    {
        await using var db = Fixture.Write();
        var ghost = new PlainRow { Id = int.MaxValue - 1, Name = "ghost", Counter = 0 };

        var error = await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.PlainRows.UpdateAsync(ghost, Ct));

        Assert.Equal(typeof(PlainRow), error.EntityType);
        Assert.Equal([(object?)(int.MaxValue - 1)], error.KeyValues);
        Assert.IsAssignableFrom<MicroUpdateException>(error);
    }

    [Fact]
    [Trait("Requirement", "WRT-3")]
    [Trait("Requirement", "MAP-7")]
    public async Task Update_and_delete_by_composite_key()
    {
        await using var db = Fixture.Write();
        var student = Random.Shared.Next(1_000_000, int.MaxValue);
        var math = new Enrollment { StudentId = student, CourseId = "MATH", Grade = 3 };
        var physics = new Enrollment { StudentId = student, CourseId = "PHYS", Grade = 4 };
        await db.Enrollments.InsertRangeAsync([math, physics], Ct);

        math.Grade = 5;
        await db.Enrollments.UpdateAsync(math, Ct);
        await db.Enrollments.DeleteAsync(physics, Ct);

        var remaining = await db.Enrollments.Where(e => e.StudentId == student).ToListAsync(Ct);
        Assert.Equal(("MATH", 5), (Assert.Single(remaining).CourseId, remaining[0].Grade));
        var error = await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.Enrollments.DeleteAsync(physics, Ct));
        Assert.Equal([(object?)student, "PHYS"], error.KeyValues);
    }

    // ------------------------------------------------------------------ WRT-4

    [Fact]
    [Trait("Requirement", "WRT-4")]
    public async Task DeleteAsync_removes_the_row_and_a_second_delete_throws()
    {
        var id = await InsertPlainRowRawAsync(Unique("del"), null, 0);
        await using var db = Fixture.Write();
        var row = new PlainRow { Id = id, Name = "irrelevant: only the key matters", Counter = 0 };

        await db.PlainRows.DeleteAsync(row, Ct);

        Assert.Null(await RawPlainRowAsync(id));
        var error = await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.PlainRows.DeleteAsync(row, Ct));
        Assert.Equal(typeof(PlainRow), error.EntityType);
    }

    // ------------------------------------------------------------------ WRT-5

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public async Task ExecuteUpdateAsync_with_values_expressions_and_captured_variables()
    {
        var batch = Unique("xu");
        for (var i = 1; i <= 3; i++)
        {
            await Fixture.InsertRawAsync("Gadgets", new Dictionary<string, string> { ["Name"] = Lit("g" + i), ["Batch"] = Lit(batch), ["Price"] = Num(i), ["Quantity"] = Num(i) }, Ct);
        }

        await using var db = Fixture.Write();
        var suffix = "-x";

        var affected = await db.Gadgets.Where(g => g.Batch == batch && g.Quantity >= 2).ExecuteUpdateAsync(
            s => s.SetProperty(g => g.Quantity, g => g.Quantity + 10)
                  .SetProperty(g => g.Notes, "bulk")
                  .SetProperty(g => g.Name, g => g.Name + suffix),
            Ct);

        Assert.Equal(2, affected);
        var rows = await db.Gadgets.Where(g => g.Batch == batch).OrderBy(g => g.Price).ToListAsync(Ct);
        AssertSeq([("g1", 1, (string?)null), ("g2-x", 12, "bulk"), ("g3-x", 13, "bulk")], rows.Select(r => (r.Name, r.Quantity, r.Notes)));
        AssertSeq([1.00m, 24.00m, 39.00m], rows.Select(r => r.TotalValue));
    }

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public async Task ExecuteUpdateAsync_can_set_null_and_returns_zero_when_nothing_matches()
    {
        var id = await InsertPlainRowRawAsync(Unique("xun"), "x", 1);
        await using var db = Fixture.Write();

        Assert.Equal(1, await db.PlainRows.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Notes, (string?)null), Ct));
        Assert.Equal(0, await db.PlainRows.Where(r => r.Id == -1).ExecuteUpdateAsync(s => s.SetProperty(r => r.Counter, 1), Ct));
        Assert.Null((await RawPlainRowAsync(id))?.Notes);
    }

    [Fact]
    [Trait("Requirement", "WRT-5")]
    public async Task ExecuteDeleteAsync_returns_the_row_count()
    {
        var name = Unique("xd");
        for (var i = 0; i < 4; i++)
        {
            await InsertPlainRowRawAsync(name, null, i);
        }

        await using var db = Fixture.Write();

        Assert.Equal(2, await db.PlainRows.Where(r => r.Name == name && r.Counter >= 2).ExecuteDeleteAsync(Ct));
        Assert.Equal(0, await db.PlainRows.Where(r => r.Name == name && r.Counter >= 2).ExecuteDeleteAsync(Ct));
        Assert.Equal(2L, await CountWhereAsync("PlainRows", "Name", Lit(name)));
    }

    [Fact]
    [Trait("Requirement", "WRT-5")]
    [Trait("Requirement", "REL-2")]
    public async Task ExecuteDeleteAsync_with_a_navigation_predicate()
    {
        var parentName = Unique("xdp");
        var parentId = await Fixture.InsertRawAsync("Parents", new Dictionary<string, string> { ["Name"] = Lit(parentName) }, Ct);
        await Fixture.InsertRawAsync("Children", new Dictionary<string, string> { ["ParentId"] = Num(parentId), ["Name"] = Lit("c1") }, Ct);
        await Fixture.InsertRawAsync("Children", new Dictionary<string, string> { ["ParentId"] = Num(parentId), ["Name"] = Lit("c2") }, Ct);
        await using var db = Fixture.Write();

        var deleted = await db.Children.Where(c => c.Parent!.Name == parentName && c.Name == "c2").ExecuteDeleteAsync(Ct);

        Assert.Equal(1, deleted);
        Assert.Equal(1L, await CountWhereAsync("Children", "ParentId", Num(parentId)));
    }

    // ------------------------------------------------------------------ WRT-6

    [Fact]
    [Trait("Requirement", "WRT-6")]
    public async Task InsertAsync_ignores_child_collections()
    {
        await using var db = Fixture.Write();
        var parent = new Parent { Name = Unique("shallow"), Children = [new Child { Name = "c1" }, new Child { Name = "c2" }] };

        await db.Parents.InsertAsync(parent, Ct);

        Assert.True(parent.Id > 0);
        Assert.Equal(0L, await CountWhereAsync("Children", "ParentId", Num(parent.Id)));
        Assert.All(parent.Children, c => Assert.Equal(0, c.Id));
    }

    [Fact]
    [Trait("Requirement", "WRT-6")]
    public async Task InsertAsync_ignores_a_reference_navigation_and_uses_the_fk_property()
    {
        var existingParentId = await Fixture.InsertRawAsync("Parents", new Dictionary<string, string> { ["Name"] = Lit(Unique("p")) }, Ct);
        var bogusName = Unique("never-inserted");
        await using var db = Fixture.Write();
        var child = new Child { Name = "child", ParentId = existingParentId, Parent = new Parent { Name = bogusName } };

        await db.Children.InsertAsync(child, Ct);

        Assert.Equal(0L, await CountWhereAsync("Parents", "Name", Lit(bogusName)));
        Assert.Equal(0, child.Parent!.Id);
        Assert.Equal(existingParentId, (await db.Children.SingleAsync(c => c.Id == child.Id, Ct)).ParentId);
    }

    [Fact]
    [Trait("Requirement", "WRT-6")]
    public async Task UpdateAsync_ignores_navigations()
    {
        var parentId = await Fixture.InsertRawAsync("Parents", new Dictionary<string, string> { ["Name"] = Lit(Unique("p")) }, Ct);
        await using var db = Fixture.Write();
        var parent = await db.Parents.SingleAsync(p => p.Id == parentId, Ct);

        parent.Name = Unique("renamed");
        parent.Children.Add(new Child { Name = "not inserted" });
        await db.Parents.UpdateAsync(parent, Ct);

        Assert.Equal(1L, await CountWhereAsync("Parents", "Name", Lit(parent.Name)));
        Assert.Equal(0L, await CountWhereAsync("Children", "ParentId", Num(parentId)));
    }

    [Fact]
    [Trait("Requirement", "WRT-6")]
    public async Task DeleteAsync_has_no_client_cascade_but_database_cascades_still_run()
    {
        var parentId = await Fixture.InsertRawAsync("Parents", new Dictionary<string, string> { ["Name"] = Lit(Unique("cascade")) }, Ct);
        await Fixture.InsertRawAsync("Children", new Dictionary<string, string> { ["ParentId"] = Num(parentId), ["Name"] = Lit("c") }, Ct);
        await using var db = Fixture.Write();

        await db.Parents.DeleteAsync(new Parent { Id = parentId, Name = "x" }, Ct);

        Assert.Equal(0L, await CountWhereAsync("Parents", "Id", Num(parentId)));
        Assert.Equal(0L, await CountWhereAsync("Children", "ParentId", Num(parentId)));
    }

    // ------------------------------------------------------------------ WRT-7

    [Fact]
    [Trait("Requirement", "WRT-7")]
    public async Task Tables_with_triggers_still_read_back_generated_values()
    {
        await using var db = Fixture.Write();
        var row = new TriggeredRow { Name = Unique("trg"), Score = 1 };

        await db.TriggeredRows.InsertAsync(row, Ct);
        row.Score = 2;
        await db.TriggeredRows.UpdateAsync(row, Ct);
        var range = new[] { new TriggeredRow { Name = Unique("trg"), Score = 3 }, new TriggeredRow { Name = Unique("trg"), Score = 4 } };
        await db.TriggeredRows.InsertRangeAsync(range, Ct);

        Assert.True(row.Id > 0);
        Assert.True(range[1].Id > range[0].Id && range[0].Id > row.Id);
        Assert.Equal(2L, await Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("TriggerAudits")} WHERE {Fixture.Q("RowId")} = {row.Id}", Ct));
        Assert.Equal(2, (await db.TriggeredRows.SingleAsync(r => r.Id == row.Id, Ct)).Score);
    }

    // ------------------------------------------------------------------ WRT-8 (dropped: async-only writes)

    [Fact]
    [Trait("Requirement", "WRT-8")]
    public void Write_apis_are_async_only()
    {
        string[] writeVerbs = ["Insert", "InsertRange", "Update", "Delete", "SaveChanges", "Add", "Remove"];

        var syncWrites = typeof(MicroSet<PlainRow>).GetMethods()
            .Where(m => writeVerbs.Contains(m.Name))
            .Select(m => m.Name)
            .ToList();
        var syncBulk = typeof(MicroQueryableExtensions).GetMethods().Where(m => m.Name is "ExecuteUpdate" or "ExecuteDelete").ToList();

        Assert.Empty(syncWrites);
        Assert.Empty(syncBulk);
        Assert.All(typeof(MicroSet<PlainRow>).GetMethods().Where(m => m.Name.EndsWith("Async", StringComparison.Ordinal) && m.Name != "FindAsync"), m => Assert.True(typeof(Task).IsAssignableFrom(m.ReturnType), m.Name));
    }

    // ------------------------------------------------------------------ WRT-9

    [Fact]
    [Trait("Requirement", "WRT-9")]
    public async Task Partial_update_writes_only_the_selected_columns()
    {
        var id = await InsertPlainRowRawAsync(Unique("part"), "keep me", 1);
        await using var db = Fixture.Write();
        var row = await db.PlainRows.SingleAsync(r => r.Id == id, Ct);
        await Fixture.ExecuteAsync($"UPDATE {Fixture.Q("PlainRows")} SET {Fixture.Q("Notes")} = 'concurrent' WHERE {Fixture.Q("Id")} = {id}", Ct);

        row.Counter = 42;
        row.Notes = "should not be written";
        row.Name = "renamed-" + row.Name;
        await db.PlainRows.UpdateAsync(row, r => new { r.Counter, r.Name }, Ct);

        Assert.Equal((row.Name, "concurrent", 42), await RawPlainRowAsync(id));
    }

    [Fact]
    [Trait("Requirement", "WRT-9")]
    public async Task Partial_update_of_a_missing_row_throws()
    {
        await using var db = Fixture.Write();

        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.PlainRows.UpdateAsync(new PlainRow { Id = int.MaxValue - 2, Name = "x" }, r => new { r.Counter }, Ct));
    }
}

[Collection(PostgreSqlSpecCollection.Name)]
public sealed class PostgreSqlWrtSpecTests(PostgreSqlSpecFixture fixture) : WrtSpecTests(fixture);

[Collection(SqlServerSpecCollection.Name)]
public sealed class SqlServerWrtSpecTests(SqlServerSpecFixture fixture) : WrtSpecTests(fixture);
