namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>
/// CON-1: a database-generated token that is NULL (here: until the first update sets it) matches a row whose token is
/// still NULL, and conflicts when the row got a value since it was read.
/// </summary>
public abstract class NullTokenTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    [Fact]
    public async Task A_row_whose_token_is_null_can_be_updated_and_deleted()
    {
        await using var db = Db();
        var updated = await InsertAsync(db);
        var deleted = await InsertAsync(db);
        Assert.Null(updated.ModifiedAt);

        await db.WfxStamped.UpdateAsync(updated, Ct);
        Assert.NotNull(updated.ModifiedAt);
        await db.WfxStamped.UpdateAsync(updated, Ct);
        await db.WfxStamped.DeleteAsync(updated, Ct);
        await db.WfxStamped.DeleteAsync(deleted, Ct);

        Assert.Equal(0, await db.WfxStamped.CountAsync(s => s.Id == updated.Id || s.Id == deleted.Id, Ct));
    }

    [Fact]
    public async Task A_token_that_changed_between_null_and_a_value_is_a_conflict()
    {
        await using var db = Db();
        var stale = await InsertAsync(db);
        var current = await db.WfxStamped.SingleAsync(s => s.Id == stale.Id, Ct);
        await db.WfxStamped.UpdateAsync(current, Ct);

        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxStamped.UpdateAsync(stale, Ct));
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxStamped.DeleteAsync(stale, Ct));

        var other = await InsertAsync(db);
        other.ModifiedAt = current.ModifiedAt;
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxStamped.UpdateAsync(other, Ct));
    }

    private WfxStampedContext Db() => new(Fixture.UseProvider(new MicroContextOptionsBuilder<WfxStampedContext>()).Options);

    private static async Task<WfxStamped> InsertAsync(WfxStampedContext db)
    {
        var entity = new WfxStamped { Name = Unique("stamp") };
        await db.WfxStamped.InsertAsync(entity, Ct);
        return entity;
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlNullTokenTests(PostgreSqlWritesFixFixture fixture) : NullTokenTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerNullTokenTests(SqlServerWritesFixFixture fixture) : NullTokenTests(fixture);

public class WfxStamped
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public DateTime? ModifiedAt { get; set; }
}

public sealed class WfxStampedContext(MicroContextOptions<WfxStampedContext> options) : MicroContext(options)
{
    public MicroSet<WfxStamped> WfxStamped { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WfxStamped>(e =>
        {
            e.HasTrigger("wfx_stamp");
            e.Property(x => x.ModifiedAt).ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        });
}
