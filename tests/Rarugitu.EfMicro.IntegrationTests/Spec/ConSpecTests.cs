using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

/// <summary>CON: optimistic concurrency. Gadget has a database row version (rowversion / xmin); VersionedDoc a counter.</summary>
public abstract class ConSpecTests(SpecFixture fixture) : SpecTestBase(fixture)
{
    private static object Token(WriteDb db, Gadget gadget) => db.IsSqlServer ? Convert.ToHexString(gadget.RowVersion ?? []) : gadget.Xmin;

    private async Task<int> ArrangeGadgetAsync()
        => await Fixture.InsertRawAsync(
            "Gadgets",
            new Dictionary<string, string> { ["Name"] = "'conflict'", ["Batch"] = $"'{Unique("con")}'", ["Price"] = "1", ["Quantity"] = "1" },
            Ct);

    private async Task<int> RawVersionAsync(int id)
        => Convert.ToInt32(await Fixture.ScalarAsync($"SELECT {Fixture.Q("Version")} FROM {Fixture.Q("VersionedDocs")} WHERE {Fixture.Q("Id")} = {id}", Ct), System.Globalization.CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ CON-1

    [Fact]
    [Trait("Requirement", "CON-1")]
    [Trait("Requirement", "CON-3")]
    public async Task Row_version_detects_a_conflicting_update_between_two_contexts()
    {
        var id = await ArrangeGadgetAsync();
        await using var first = Fixture.Write();
        await using var second = Fixture.Write();
        var mine = await first.Gadgets.SingleAsync(g => g.Id == id, Ct);
        var theirs = await second.Gadgets.SingleAsync(g => g.Id == id, Ct);

        mine.Notes = "first wins";
        await first.Gadgets.UpdateAsync(mine, Ct);
        theirs.Notes = "second loses";
        var error = await Assert.ThrowsAsync<MicroConcurrencyException>(() => second.Gadgets.UpdateAsync(theirs, Ct));

        Assert.Equal(typeof(Gadget), error.EntityType);
        Assert.Equal([(object?)id], error.KeyValues);
        Assert.Contains(nameof(Gadget), error.Message);
        Assert.Equal("first wins", (await first.Gadgets.SingleAsync(g => g.Id == id, Ct)).Notes);
    }

    [Fact]
    [Trait("Requirement", "CON-1")]
    public async Task Update_reads_the_new_row_version_back_so_the_next_update_succeeds()
    {
        var id = await ArrangeGadgetAsync();
        await using var db = Fixture.Write();
        var gadget = await db.Gadgets.SingleAsync(g => g.Id == id, Ct);
        var before = Token(db, gadget);

        gadget.Quantity = 2;
        await db.Gadgets.UpdateAsync(gadget, Ct);
        var after = Token(db, gadget);
        gadget.Quantity = 3;
        await db.Gadgets.UpdateAsync(gadget, Ct);

        Assert.NotEqual(before, after);
        Assert.Equal(Token(db, gadget), Token(db, await db.Gadgets.SingleAsync(g => g.Id == id, Ct)));
        Assert.Equal(3, (await db.Gadgets.SingleAsync(g => g.Id == id, Ct)).Quantity);
    }

    [Fact]
    [Trait("Requirement", "CON-1")]
    [Trait("Requirement", "CON-3")]
    public async Task Row_version_detects_a_conflicting_delete()
    {
        var id = await ArrangeGadgetAsync();
        await using var first = Fixture.Write();
        await using var second = Fixture.Write();
        var mine = await first.Gadgets.SingleAsync(g => g.Id == id, Ct);
        var theirs = await second.Gadgets.SingleAsync(g => g.Id == id, Ct);

        mine.Notes = "changed";
        await first.Gadgets.UpdateAsync(mine, Ct);

        await Assert.ThrowsAsync<MicroConcurrencyException>(() => second.Gadgets.DeleteAsync(theirs, Ct));
        Assert.True(await first.Gadgets.AnyAsync(g => g.Id == id, Ct));

        await first.Gadgets.DeleteAsync(mine, Ct);
        Assert.False(await first.Gadgets.AnyAsync(g => g.Id == id, Ct));
    }

    [Fact]
    [Trait("Requirement", "CON-1")]
    public async Task A_bulk_ExecuteUpdate_changes_the_row_version_and_invalidates_loaded_entities()
    {
        var id = await ArrangeGadgetAsync();
        await using var db = Fixture.Write();
        var loaded = await db.Gadgets.SingleAsync(g => g.Id == id, Ct);

        await db.Gadgets.Where(g => g.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.Notes, "bulk"), Ct);
        loaded.Notes = "stale";

        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.Gadgets.UpdateAsync(loaded, Ct));
    }

    // ------------------------------------------------------------------ CON-2

    [Fact]
    [Trait("Requirement", "CON-2")]
    public async Task Version_counter_is_checked_and_incremented_in_the_same_statement()
    {
        await using var db = Fixture.Write();
        var doc = new VersionedDoc { Title = Unique("v") };
        await db.VersionedDocs.InsertAsync(doc, Ct);
        var start = doc.Version;

        doc.Title = "edit 1";
        await db.VersionedDocs.UpdateAsync(doc, Ct);
        doc.Title = "edit 2";
        await db.VersionedDocs.UpdateAsync(doc, Ct);

        Assert.Equal(start + 2, doc.Version);
        Assert.Equal(start + 2, await RawVersionAsync(doc.Id));
    }

    [Fact]
    [Trait("Requirement", "CON-2")]
    [Trait("Requirement", "CON-3")]
    public async Task Stale_version_counter_fails_and_is_not_incremented()
    {
        await using var db = Fixture.Write();
        var doc = new VersionedDoc { Title = Unique("v") };
        await db.VersionedDocs.InsertAsync(doc, Ct);
        var stale = new VersionedDoc { Id = doc.Id, Title = "stale", Version = doc.Version };

        await db.VersionedDocs.UpdateAsync(doc, Ct);
        var error = await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.VersionedDocs.UpdateAsync(stale, Ct));

        Assert.Equal(typeof(VersionedDoc), error.EntityType);
        Assert.Equal(doc.Version - 1, stale.Version);
        Assert.Equal(doc.Version, await RawVersionAsync(doc.Id));
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.VersionedDocs.DeleteAsync(stale, Ct));

        await db.VersionedDocs.DeleteAsync(doc, Ct);
        Assert.False(await db.VersionedDocs.AnyAsync(d => d.Id == doc.Id, Ct));
    }

    [Fact]
    [Trait("Requirement", "CON-2")]
    public async Task Long_version_counters_are_valid_tokens()
    {
        await using var db = new LongCounterDb(Fixture.Options<LongCounterDb>());

        var entityType = db.Model.GetEntityType(typeof(LongCounterEntity));

        Assert.NotNull(entityType.FindProperty(nameof(LongCounterEntity.Revision)));
    }

    // ------------------------------------------------------------------ CON-4

    [Fact]
    [Trait("Requirement", "CON-4")]
    [Trait("Requirement", "MAP-11")]
    public async Task ConcurrencyCheck_on_a_business_column_is_rejected_by_model_validation()
    {
        await using var db = new BusinessTokenDb(Fixture.Options<BusinessTokenDb>());

        var error = Assert.ThrowsAny<Exception>(() => db.Model);

        Assert.IsNotType<NotImplementedException>(error);
        Assert.Contains(nameof(BusinessTokenEntity), error.Message);
        Assert.Contains(nameof(BusinessTokenEntity.Name), error.Message);
        Assert.Contains("concurrency", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Requirement", "CON-4")]
    [Trait("Requirement", "MAP-11")]
    public async Task IsConcurrencyToken_on_a_business_column_is_rejected_and_queries_fail_too()
    {
        await using var db = new FluentTokenDb(Fixture.Options<FluentTokenDb>());

        var error = Assert.ThrowsAny<Exception>(() => db.Model);
        var queryError = await Assert.ThrowsAnyAsync<Exception>(() => db.Items.ToListAsync(Ct));

        Assert.Contains(nameof(FluentTokenEntity.Price), error.Message);
        Assert.Contains("concurrency", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(FluentTokenEntity.Price), queryError.Message);
    }
}

[Collection(PostgreSqlSpecCollection.Name)]
public sealed class PostgreSqlConSpecTests(PostgreSqlSpecFixture fixture) : ConSpecTests(fixture);

[Collection(SqlServerSpecCollection.Name)]
public sealed class SqlServerConSpecTests(SqlServerSpecFixture fixture) : ConSpecTests(fixture);
