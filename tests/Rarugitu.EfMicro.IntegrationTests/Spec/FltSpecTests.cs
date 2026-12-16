using Rarugitu.EfMicro.IntegrationTests.Spec.Domain;
using Rarugitu.EfMicro.IntegrationTests.Spec.Infrastructure;

namespace Rarugitu.EfMicro.IntegrationTests.Spec;

/// <summary>
/// FLT: global query filters. Seed docs: 1 A-live-1 (A, folder 1), 2 A-live-2 (A, 1), 3 A-deleted (A, 1, deleted),
/// 4 A-live-3 (A, 2), 5 B-live-1 (B, 1), 6 B-deleted (B, 2, deleted). DocRefs 1→doc 1, 2→doc 3, 3→doc 5.
/// Memos: 1 current-1, 2 archived, 3 current-2. Write tests use their own folder so the seed stays intact.
/// </summary>
public abstract class FltSpecTests(SpecFixture fixture) : SpecTestBase(fixture)
{
    private static int[] Ids(IEnumerable<Doc> docs) => Sorted(docs.Select(d => d.Id));

    /// <summary>Creates (with raw SQL) a folder with three docs: tenant A live, tenant A deleted, tenant B live.</summary>
    private async Task<(int FolderId, Doc ALive, Doc ADeleted, Doc BLive)> ArrangeFolderAsync()
    {
        var folderId = await Fixture.InsertRawAsync("Folders", new Dictionary<string, string> { ["Name"] = $"'{Unique("folder")}'" }, Ct);
        return (folderId, await DocAsync("a-live", Tenants.A, false), await DocAsync("a-deleted", Tenants.A, true), await DocAsync("b-live", Tenants.B, false));

        async Task<Doc> DocAsync(string title, Guid tenant, bool deleted)
        {
            var id = await Fixture.InsertRawAsync(
                "Docs",
                new Dictionary<string, string>
                {
                    ["FolderId"] = folderId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["Title"] = $"'{title}'",
                    ["IsDeleted"] = Fixture.Bool(deleted),
                    ["TenantId"] = $"'{tenant}'",
                },
                Ct);
            return new Doc { Id = id, FolderId = folderId, Title = title, TenantId = tenant, IsDeleted = deleted };
        }
    }

    private Task<object?> RawTitleAsync(int docId)
        => Fixture.ScalarAsync($"SELECT {Fixture.Q("Title")} FROM {Fixture.Q("Docs")} WHERE {Fixture.Q("Id")} = {docId}", Ct);

    // ------------------------------------------------------------------ FLT-1 / FLT-2: reads

    [Fact]
    [Trait("Requirement", "FLT-1")]
    [Trait("Requirement", "FLT-2")]
    public async Task Named_filters_apply_together_at_the_top_level()
    {
        await using var db = Fixture.Filter(Tenants.A);

        AssertSeq([1, 2, 4], Ids(await db.Docs.Where(d => d.Id <= 6).ToListAsync(Ct)));
        Assert.Equal(3, await db.Docs.CountAsync(d => d.Id <= 6, Ct));
        Assert.False(await db.Docs.AnyAsync(d => d.Id == 3, Ct));
        Assert.False(await db.Docs.AnyAsync(d => d.Id == 5, Ct));
        Assert.True(await db.Docs.AnyAsync(d => d.Id == 1, Ct));
    }

    [Fact]
    [Trait("Requirement", "FLT-1")]
    public async Task An_unnamed_filter_applies_and_is_lifted_by_IgnoreQueryFilters()
    {
        await using var db = Fixture.Filter(Tenants.A);

        AssertSeq([1, 3], Sorted((await db.Memos.Where(m => m.Id <= 3).ToListAsync(Ct)).Select(m => m.Id)));
        AssertSeq([1, 2, 3], Sorted((await db.Memos.IgnoreQueryFilters().Where(m => m.Id <= 3).ToListAsync(Ct)).Select(m => m.Id)));
    }

    [Fact]
    [Trait("Requirement", "FLT-2")]
    [Trait("Requirement", "QRY-6")]
    public async Task FindAsync_does_not_return_filtered_rows()
    {
        await using var db = Fixture.Filter(Tenants.A);

        Assert.NotNull(await db.Docs.FindAsync([1], Ct));
        Assert.Null(await db.Docs.FindAsync([3], Ct));
        Assert.Null(await db.Docs.FindAsync([5], Ct));
    }

    [Fact]
    [Trait("Requirement", "FLT-2")]
    [Trait("Requirement", "REL-3")]
    public async Task Filters_apply_inside_Include()
    {
        await using var db = Fixture.Filter(Tenants.A);

        var folders = await db.Folders.Include(f => f.Docs).Where(f => f.Id <= 2).OrderBy(f => f.Id).ToListAsync(Ct);

        AssertSeq([1, 2], Ids(folders[0].Docs));
        AssertSeq([4], Ids(folders[1].Docs));
    }

    [Fact]
    [Trait("Requirement", "FLT-2")]
    [Trait("Requirement", "REL-2")]
    public async Task Filters_apply_to_collection_navigations_and_subqueries()
    {
        await using var db = Fixture.Filter(Tenants.A);

        var counts = await db.Folders.Where(f => f.Id <= 2).OrderBy(f => f.Id).Select(f => f.Docs.Count()).ToListAsync(Ct);
        var withDeletedTitle = await db.Folders.Where(f => f.Docs.Any(d => d.Title == "A-deleted")).ToListAsync(Ct);
        var withOtherTenantTitle = await db.Folders.Where(f => f.Docs.Any(d => d.Title == "B-live-1")).ToListAsync(Ct);
        var visibleIds = db.Docs.Select(d => d.Id);
        var refsToVisible = await db.DocRefs.Where(r => r.Id <= 3 && visibleIds.Contains(r.DocId)).ToListAsync(Ct);

        AssertSeq([2, 1], counts);
        Assert.Empty(withDeletedTitle);
        Assert.Empty(withOtherTenantTitle);
        AssertSeq([1], Sorted(refsToVisible.Select(r => r.Id)));
    }

    [Fact]
    [Trait("Requirement", "FLT-2")]
    [Trait("Requirement", "REL-2")]
    public async Task Filters_apply_to_reference_navigation_joins()
    {
        await using var db = Fixture.Filter(Tenants.A);

        Assert.Equal(1, await db.DocRefs.CountAsync(r => r.Doc.Title == "A-live-1", Ct));
        Assert.Equal(0, await db.DocRefs.CountAsync(r => r.Doc.Title == "A-deleted", Ct));
        Assert.Equal(0, await db.DocRefs.CountAsync(r => r.Doc.Title == "B-live-1", Ct));
    }

    // ------------------------------------------------------------------ FLT-3

    [Fact]
    [Trait("Requirement", "FLT-3")]
    public async Task The_tenant_value_is_read_from_each_context_instance()
    {
        await using var a = Fixture.Filter(Tenants.A);
        await using var b = Fixture.Filter(Tenants.B);

        AssertSeq([1, 2, 4], Ids(await a.Docs.Where(d => d.Id <= 6).ToListAsync(Ct)));
        AssertSeq([5], Ids(await b.Docs.Where(d => d.Id <= 6).ToListAsync(Ct)));
        AssertSeq([1, 2, 4], Ids(await a.Docs.Where(d => d.Id <= 6).ToListAsync(Ct)));
    }

    [Fact]
    [Trait("Requirement", "FLT-3")]
    [Trait("Requirement", "CTX-4")]
    public async Task Two_tenants_query_in_parallel_with_one_cached_plan()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(async i =>
        {
            var tenant = i % 2 == 0 ? Tenants.A : Tenants.B;
            await using var db = Fixture.Filter(tenant);
            return (tenant, ids: Ids(await db.Docs.Where(d => d.Id <= 6).ToListAsync(Ct)));
        }));

        Assert.All(results, r => Assert.Equal(r.tenant == Tenants.A ? [1, 2, 4] : new[] { 5 }, r.ids));
    }

    [Fact]
    [Trait("Requirement", "FLT-3")]
    public async Task Changing_the_tenant_on_an_instance_is_picked_up_by_the_next_query()
    {
        await using var db = Fixture.Filter(Tenants.A);

        var asA = await db.Docs.CountAsync(d => d.Id <= 6, Ct);
        db.TenantId = Tenants.B;
        var asB = await db.Docs.CountAsync(d => d.Id <= 6, Ct);

        Assert.Equal((3, 1), (asA, asB));
    }

    // ------------------------------------------------------------------ FLT-4

    [Fact]
    [Trait("Requirement", "FLT-4")]
    public async Task IgnoreQueryFilters_lifts_all_or_only_the_named_filters()
    {
        await using var db = Fixture.Filter(Tenants.A);

        AssertSeq([1, 2, 3, 4, 5, 6], Ids(await db.Docs.IgnoreQueryFilters().Where(d => d.Id <= 6).ToListAsync(Ct)));
        AssertSeq([1, 2, 3, 4], Ids(await db.Docs.IgnoreQueryFilters([FilterDb.SoftDelete]).Where(d => d.Id <= 6).ToListAsync(Ct)));
        AssertSeq([1, 2, 4, 5], Ids(await db.Docs.IgnoreQueryFilters([FilterDb.Tenant]).Where(d => d.Id <= 6).ToListAsync(Ct)));
        AssertSeq([1, 2, 3, 4, 5, 6], Ids(await db.Docs.IgnoreQueryFilters([FilterDb.Tenant, FilterDb.SoftDelete]).Where(d => d.Id <= 6).ToListAsync(Ct)));

        // The same shape with and without IgnoreQueryFilters must not share a cached plan.
        AssertSeq([1, 2, 4], Ids(await db.Docs.Where(d => d.Id <= 6).ToListAsync(Ct)));
    }

    [Fact]
    [Trait("Requirement", "FLT-4")]
    public async Task IgnoreQueryFilters_on_the_root_also_lifts_filters_in_includes()
    {
        await using var db = Fixture.Filter(Tenants.A);

        var inbox = await db.Folders.IgnoreQueryFilters([FilterDb.SoftDelete]).Include(f => f.Docs).SingleAsync(f => f.Id == 1, Ct);

        AssertSeq([1, 2, 3], Ids(inbox.Docs));
    }

    // ------------------------------------------------------------------ FLT-2: ExecuteUpdate / ExecuteDelete

    [Fact]
    [Trait("Requirement", "FLT-2")]
    [Trait("Requirement", "WRT-5")]
    public async Task ExecuteUpdate_and_ExecuteDelete_only_touch_rows_inside_the_filters()
    {
        var (folderId, aLive, aDeleted, bLive) = await ArrangeFolderAsync();
        await using var db = Fixture.Filter(Tenants.A);

        var updated = await db.Docs.Where(d => d.FolderId == folderId).ExecuteUpdateAsync(s => s.SetProperty(d => d.Title, "touched"), Ct);

        Assert.Equal(1, updated);
        Assert.Equal("touched", await RawTitleAsync(aLive.Id));
        Assert.Equal("a-deleted", await RawTitleAsync(aDeleted.Id));
        Assert.Equal("b-live", await RawTitleAsync(bLive.Id));

        var deleted = await db.Docs.Where(d => d.FolderId == folderId).ExecuteDeleteAsync(Ct);

        Assert.Equal(1, deleted);
        Assert.Equal(2L, await Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("Docs")} WHERE {Fixture.Q("FolderId")} = {folderId}", Ct));
    }

    [Fact]
    [Trait("Requirement", "FLT-4")]
    [Trait("Requirement", "WRT-5")]
    public async Task Bulk_purge_after_lifting_the_soft_delete_filter()
    {
        var (folderId, _, aDeleted, bLive) = await ArrangeFolderAsync();
        await using var db = Fixture.Filter(Tenants.A);

        var purged = await db.Docs.IgnoreQueryFilters([FilterDb.SoftDelete]).Where(d => d.FolderId == folderId && d.IsDeleted).ExecuteDeleteAsync(Ct);

        Assert.Equal(1, purged);
        Assert.Null(await RawTitleAsync(aDeleted.Id));
        Assert.Equal("b-live", await RawTitleAsync(bLive.Id));
    }

    // ------------------------------------------------------------------ FLT-5

    [Fact]
    [Trait("Requirement", "FLT-5")]
    public async Task Write_filter_blocks_UpdateAsync_of_another_tenants_row()
    {
        var (_, aLive, _, _) = await ArrangeFolderAsync();
        await using var tenantB = Fixture.Filter(Tenants.B);
        aLive.Title = "hijacked";

        var error = await Assert.ThrowsAsync<MicroConcurrencyException>(() => tenantB.Docs.UpdateAsync(aLive, Ct));

        Assert.Equal(typeof(Doc), error.EntityType);
        Assert.Equal("a-live", await RawTitleAsync(aLive.Id));
    }

    [Fact]
    [Trait("Requirement", "FLT-5")]
    public async Task Write_filter_blocks_DeleteAsync_of_another_tenants_row()
    {
        var (_, aLive, _, _) = await ArrangeFolderAsync();
        await using var tenantB = Fixture.Filter(Tenants.B);

        await Assert.ThrowsAsync<MicroConcurrencyException>(() => tenantB.Docs.DeleteAsync(aLive, Ct));

        Assert.Equal("a-live", await RawTitleAsync(aLive.Id));
    }

    [Fact]
    [Trait("Requirement", "FLT-5")]
    public async Task Cross_tenant_write_failure_looks_exactly_like_a_missing_row()
    {
        var (folderId, aLive, _, _) = await ArrangeFolderAsync();
        await using var tenantB = Fixture.Filter(Tenants.B);
        var missing = new Doc { Id = int.MaxValue - 7, FolderId = folderId, Title = "ghost", TenantId = Tenants.B };

        var crossTenant = await Assert.ThrowsAsync<MicroConcurrencyException>(() => tenantB.Docs.UpdateAsync(aLive, Ct));
        var notFound = await Assert.ThrowsAsync<MicroConcurrencyException>(() => tenantB.Docs.UpdateAsync(missing, Ct));

        Assert.Equal(notFound.GetType(), crossTenant.GetType());
        Assert.Equal(
            notFound.Message.Replace(missing.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), "#", StringComparison.Ordinal),
            crossTenant.Message.Replace(aLive.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), "#", StringComparison.Ordinal));
        Assert.DoesNotContain("tenant", crossTenant.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("filter", crossTenant.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Requirement", "FLT-5")]
    public async Task Own_tenant_writes_succeed()
    {
        var (_, aLive, _, _) = await ArrangeFolderAsync();
        await using var tenantA = Fixture.Filter(Tenants.A);
        aLive.Title = "renamed";

        await tenantA.Docs.UpdateAsync(aLive, Ct);
        Assert.Equal("renamed", await RawTitleAsync(aLive.Id));

        await tenantA.Docs.DeleteAsync(aLive, Ct);
        Assert.Null(await RawTitleAsync(aLive.Id));
    }

    [Fact]
    [Trait("Requirement", "FLT-5")]
    public async Task Filters_without_applyToWrites_do_not_constrain_UpdateAsync_or_DeleteAsync()
    {
        var (_, _, aDeleted, _) = await ArrangeFolderAsync();
        await using var tenantA = Fixture.Filter(Tenants.A);
        aDeleted.Title = "restored-title";

        // The soft-delete filter would hide this row from queries, but entity writes by key ignore it (EF parity).
        await tenantA.Docs.UpdateAsync(aDeleted, Ct);
        Assert.Equal("restored-title", await RawTitleAsync(aDeleted.Id));

        await tenantA.Docs.DeleteAsync(aDeleted, Ct);
        Assert.Null(await RawTitleAsync(aDeleted.Id));
    }

    [Fact]
    [Trait("Requirement", "FLT-5")]
    public async Task A_tenant_cannot_move_its_row_by_writing_with_the_wrong_context()
    {
        var (_, _, _, bLive) = await ArrangeFolderAsync();
        await using var tenantA = Fixture.Filter(Tenants.A);
        bLive.TenantId = Tenants.A;

        await Assert.ThrowsAsync<MicroConcurrencyException>(() => tenantA.Docs.UpdateAsync(bLive, Ct));

        Assert.Equal(
            Tenants.B,
            Guid.Parse(Convert.ToString(await Fixture.ScalarAsync($"SELECT {Fixture.Q("TenantId")} FROM {Fixture.Q("Docs")} WHERE {Fixture.Q("Id")} = {bLive.Id}", Ct), System.Globalization.CultureInfo.InvariantCulture)!));
    }

    // ------------------------------------------------------------------ FLT-6

    [Fact]
    [Trait("Requirement", "FLT-6")]
    public async Task Inserts_are_not_constrained_by_filters()
    {
        await using var tenantA = Fixture.Filter(Tenants.A);
        await using var tenantB = Fixture.Filter(Tenants.B);
        var folder = new Folder { Name = Unique("flt6") };
        await tenantA.Folders.InsertAsync(folder, Ct);
        var forB = new Doc { FolderId = folder.Id, Title = "inserted-by-a-for-b", TenantId = Tenants.B };
        var deleted = new Doc { FolderId = folder.Id, Title = "inserted-deleted", TenantId = Tenants.A, IsDeleted = true };

        await tenantA.Docs.InsertAsync(forB, Ct);
        await tenantA.Docs.InsertAsync(deleted, Ct);

        Assert.True(forB.Id > 0);
        Assert.True(deleted.Id > 0);
        Assert.False(await tenantA.Docs.AnyAsync(d => d.Id == forB.Id, Ct));
        Assert.True(await tenantB.Docs.AnyAsync(d => d.Id == forB.Id, Ct));
        Assert.Equal("inserted-deleted", await RawTitleAsync(deleted.Id));
    }
}

[Collection(PostgreSqlSpecCollection.Name)]
public sealed class PostgreSqlFltSpecTests(PostgreSqlSpecFixture fixture) : FltSpecTests(fixture);

[Collection(SqlServerSpecCollection.Name)]
public sealed class SqlServerFltSpecTests(SqlServerSpecFixture fixture) : FltSpecTests(fixture);
