using System.ComponentModel.DataAnnotations.Schema;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>
/// FLT-5, QRY-9: an <c>applyToWrites</c> filter over an in-memory collection uses each execution's values in
/// <c>UpdateAsync</c> and <c>DeleteAsync</c>, as it does in queries.
/// </summary>
public abstract class WriteFilterCollectionTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    public static TheoryData<string, int?[]> Lists => new()
    {
        { "one", [1] },
        { "three", [1, 3, 4] },
        { "empty", [] },
        { "null", [null] },
        { "null and values", [null, 2, 4] },
        { "sizes with the same padding", [1, 2, 3, 4] },
        { "longer than the parameter limit", [.. Enumerable.Range(3, 3000).Select(i => (int?)i)] },
    };

    [Theory]
    [MemberData(nameof(Lists), DisableDiscoveryEnumeration = true)]
    public async Task Entity_writes_reach_exactly_the_rows_whose_value_is_in_the_list(string name, int?[] tenants)
    {
        Assert.NotEmpty(name);
        await CheckAsync(new WfcListContext(Options<WfcListContext>()) { Tenants = [.. tenants] }, tenants);
        await CheckAsync(new WfcArrayContext(Options<WfcArrayContext>()) { Tenants = tenants }, tenants);

        // The list of another instance of the same context type, through the same cached plan.
        await CheckAsync(new WfcListContext(Options<WfcListContext>()) { Tenants = [2] }, [2]);
    }

    [Fact]
    public async Task A_sequence_is_read_once_per_write()
    {
        var reads = 0;
        IEnumerable<int?> Sequence()
        {
            reads++;
            yield return 1;
            yield return 4;
        }

        await ResetAsync();
        await using var db = new WfcSequenceContext(Options<WfcSequenceContext>()) { Tenants = Sequence() };
        await db.Docs.UpdateAsync(Doc(1), Ct);

        Assert.Equal(1, reads);
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.Docs.UpdateAsync(Doc(2), Ct));
    }

    [Fact]
    public Task A_literal_array_and_a_negated_list_work()
        => CheckAsync(new WfcLiteralContext(Options<WfcLiteralContext>()) { Tenants = [3, null] }, [1, 2]);

    private async Task CheckAsync(WfcContext context, int?[] tenants)
    {
        await using var db = context;
        await ResetAsync();
        var expected = Enumerable.Range(1, 5).Where(id => tenants.Contains(Tenant(id))).ToList();
        Assert.Equal(expected, (await db.Docs.Select(d => d.Id).ToListAsync(Ct)).Order());

        Assert.Equal(expected, await WritableAsync(d => db.Docs.UpdateAsync(d, Ct)));
        Assert.Equal(expected, await WritableAsync(d => db.Docs.UpdateAsync(d, x => new { x.Text }, Ct)));
        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            Assert.Equal(expected, await WritableAsync(d => db.Docs.DeleteAsync(d, Ct)));
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(5 - expected.Count, await Fixture.CountAsync($"SELECT COUNT(*) FROM {Fixture.Q("WfcDocs")}", Ct));
    }

    private Task ResetAsync()
        => Fixture.ExecuteAsync(
            $"DELETE FROM {Fixture.Q("WfcDocs")}; INSERT INTO {Fixture.Q("WfcDocs")} VALUES (1, 1, 'a'), (2, 2, 'b'), (3, 3, 'c'), (4, 4, 'd'), (5, NULL, 'e');", Ct);

    private MicroContextOptions<TContext> Options<TContext>()
        where TContext : MicroContext
        => Fixture.UseProvider(new MicroContextOptionsBuilder<TContext>()).Options;

    private static int? Tenant(int id) => id == 5 ? null : id;

    private static WfcDoc Doc(int id) => new() { Id = id, TenantId = Tenant(id), Text = "w" };

    private static async Task<List<int>> WritableAsync(Func<WfcDoc, Task> write)
    {
        var written = new List<int>();
        for (var id = 1; id <= 5; id++)
        {
            try
            {
                await write(Doc(id));
                written.Add(id);
            }
            catch (MicroConcurrencyException)
            {
            }
        }

        return written;
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlWriteFilterCollectionTests(PostgreSqlWritesFixFixture fixture) : WriteFilterCollectionTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerWriteFilterCollectionTests(SqlServerWritesFixFixture fixture) : WriteFilterCollectionTests(fixture);

[Table("WfcDocs")]
public class WfcDoc
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public int? TenantId { get; set; }

    public string Text { get; set; } = "";
}

public abstract class WfcContext(MicroContextOptions options) : MicroContext(options)
{
    public MicroSet<WfcDoc> Docs { get; set; } = null!;
}

public sealed class WfcListContext(MicroContextOptions<WfcListContext> options) : WfcContext(options)
{
    public List<int?> Tenants { get; set; } = [];

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WfcDoc>().HasQueryFilter("T", d => Tenants.Contains(d.TenantId), applyToWrites: true);
}

public sealed class WfcArrayContext(MicroContextOptions<WfcArrayContext> options) : WfcContext(options)
{
    public int?[] Tenants { get; set; } = [];

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WfcDoc>().HasQueryFilter("T", d => Tenants.Contains(d.TenantId), applyToWrites: true);
}

public sealed class WfcSequenceContext(MicroContextOptions<WfcSequenceContext> options) : WfcContext(options)
{
    public IEnumerable<int?> Tenants { get; set; } = [];

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WfcDoc>().HasQueryFilter("T", d => Tenants.Contains(d.TenantId), applyToWrites: true);
}

public sealed class WfcLiteralContext(MicroContextOptions<WfcLiteralContext> options) : WfcContext(options)
{
    public List<int?> Tenants { get; set; } = [];

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WfcDoc>().HasQueryFilter("T", d => new int?[] { 1, 2, 3 }.Contains(d.TenantId) && !Tenants.Contains(d.TenantId), applyToWrites: true);
}
