using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Common;
using System.Transactions;
using Rarugitu.EfMicro.Diagnostics;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>
/// TX-1, W-13: a write that throws leaves nothing behind in its transaction, which stays usable, and a database error is a
/// <see cref="MicroUpdateException"/> that names the entity, wherever the error comes up.
/// </summary>
public abstract class FailedWriteTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    [Theory]
    [InlineData("InsertAsync", false)]
    [InlineData("InsertRangeAsync", false)]
    [InlineData("UpdateAsync", false)]
    [InlineData("InsertAsync", true)]
    [InlineData("InsertRangeAsync", true)]
    [InlineData("UpdateAsync", true)]
    public async Task A_write_whose_generated_value_cannot_be_converted_is_undone(string operation, bool inScope)
    {
        // SQL Server: a single-row write in a TransactionScope has no savepoint (docs/providers.md).
        Assert.SkipWhen(Fixture.IsSqlServer && inScope, "No savepoint.");
        await using var db = Db();
        await ResetAsync();
        await Fixture.ExecuteAsync($"INSERT INTO {Fixture.Q("WfxKinds")} ({Fixture.Q("Id")}, {Fixture.Q("Name")}) VALUES (1, 'old');", Ct);

        async Task WriteAsync()
        {
            await Assert.ThrowsAsync<ArgumentException>(() => operation switch
            {
                "InsertAsync" => db.Kinds.InsertAsync(new WfxKind { Id = 2, Name = "new" }, Ct),
                "InsertRangeAsync" => db.Kinds.InsertRangeAsync([new WfxKind { Id = 2, Name = "new" }, new WfxKind { Id = 3, Name = "new 3" }], Ct),
                _ => db.Kinds.UpdateAsync(new WfxKind { Id = 1, Name = "new" }, Ct),
            });

            // The transaction is still usable.
            await db.Nodes.InsertAsync(new WfxNode { Id = 1 }, Ct);
        }

        if (inScope)
        {
            using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
            await WriteAsync();
            scope.Complete();
        }
        else
        {
            await using var tx = await db.BeginTransactionAsync(Ct);
            await WriteAsync();
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(["old"], await db.Kinds.Select(k => k.Name).ToListAsync(Ct));
        Assert.Equal(1, await db.Nodes.CountAsync(Ct));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_constraint_checked_at_the_commit_fails_like_any_other(int count)
    {
        await using var db = Db();
        await ResetAsync();

        var error = await Assert.ThrowsAsync<MicroUpdateException>(
            () => db.Nodes.InsertRangeAsync(Enumerable.Range(1, count).Select(i => new WfxNode { Id = i, ParentId = 99 }), Ct));

        Assert.IsAssignableFrom<DbException>(error.InnerException);
        Assert.Equal(typeof(WfxNode), error.EntityType);
        Assert.Equal(0, await db.Nodes.CountAsync(Ct));
    }

    [Fact]
    public async Task A_range_of_one_names_the_index_of_its_entity()
    {
        await using var db = Db();
        await ResetAsync();
        await db.Nodes.InsertAsync(new WfxNode { Id = 1 }, Ct);

        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.Nodes.InsertRangeAsync([new WfxNode { Id = 1 }], Ct));

        Assert.Equal(0, error.EntityIndex);
        Assert.Null((await Assert.ThrowsAsync<MicroUpdateException>(() => db.Nodes.InsertAsync(new WfxNode { Id = 1 }, Ct))).EntityIndex);
    }

    [Theory]
    [InlineData("InsertAsync")]
    [InlineData("UpdateAsync")]
    [InlineData("DeleteAsync")]
    public async Task A_failed_hook_that_throws_leaves_the_transaction_usable(string operation)
    {
        await using var db = Db(new ThrowingHook());
        await ResetAsync();
        await db.Nodes.InsertAsync(new WfxNode { Id = 1 }, Ct);
        await db.Nodes.InsertAsync(new WfxNode { Id = 2, NextId = 1 }, Ct);

        await using (var tx = await db.BeginTransactionAsync(Ct))
        {
            var error = await Assert.ThrowsAsync<ApplicationException>(() => operation switch
            {
                "InsertAsync" => db.Nodes.InsertAsync(new WfxNode { Id = 1 }, Ct),
                "UpdateAsync" => db.Nodes.UpdateAsync(new WfxNode { Id = 2, NextId = 99 }, Ct),
                _ => db.Nodes.DeleteAsync(new WfxNode { Id = 1 }, Ct),
            });
            Assert.Equal("hook", error.Message);

            await db.Nodes.InsertAsync(new WfxNode { Id = 3 }, Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(3, await db.Nodes.CountAsync(Ct));
    }

    private Task ResetAsync()
        => Fixture.ExecuteAsync($"DELETE FROM {Fixture.Q("WfxKinds")}; DELETE FROM {Fixture.Q("WfxNodes")};", Ct);

    private WfxFailedContext Db(params IMicroCommandInterceptor[] interceptors)
        => new(Fixture.UseProvider(new MicroContextOptionsBuilder<WfxFailedContext>().AddInterceptors(interceptors)).Options);

    private sealed class ThrowingHook : IMicroCommandInterceptor
    {
        public ValueTask CommandFailedAsync(DbCommand command, MicroCommandEventData eventData, CancellationToken cancellationToken)
            => throw new ApplicationException("hook");
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlFailedWriteTests(PostgreSqlWritesFixFixture fixture) : FailedWriteTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerFailedWriteTests(SqlServerWritesFixFixture fixture) : FailedWriteTests(fixture);

public enum WfxKindName
{
    Plain,
}

public class WfxKind
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public WfxKindName Kind { get; set; }
}

public class WfxNode
{
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    /// <summary>A foreign key checked at the commit (PostgreSQL).</summary>
    public int? ParentId { get; set; }

    public int? NextId { get; set; }
}

public sealed class WfxFailedContext(MicroContextOptions<WfxFailedContext> options) : MicroContext(options)
{
    public MicroSet<WfxKind> Kinds { get; set; } = null!;

    public MicroSet<WfxNode> Nodes { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WfxKind>().ToTable("WfxKinds").Property(k => k.Kind).HasConversion<string>().ValueGeneratedOnAddOrUpdate();
        modelBuilder.Entity<WfxNode>().ToTable("WfxNodes");
    }
}
