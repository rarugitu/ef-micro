using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Common;
using System.Transactions;
using Rarugitu.EfMicro.Diagnostics;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>
/// WRT-7: generated values read back from a table with triggers are those the triggers left in the row (SQL Server's
/// OUTPUT returns the row as it was before AFTER triggers ran), and a row a trigger did not store is not reported as
/// written. The PostgreSQL triggers run before the write, where <c>RETURNING</c> sees their effect.
/// </summary>
public abstract class TriggerReadBackTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    private WfxTriggerContext Db(params IMicroCommandInterceptor[] interceptors)
    {
        var builder = Fixture.UseProvider(new MicroContextOptionsBuilder<WfxTriggerContext>());
        builder.AddInterceptors(interceptors);
        return new WfxTriggerContext(builder.Options);
    }

    [Fact]
    public async Task A_token_changed_by_a_trigger_is_read_back_so_the_next_update_succeeds()
    {
        await using var db = Db();
        var entity = new WfxTouched { Name = Unique("touch") };

        await db.WfxTouched.InsertAsync(entity, Ct);
        Assert.Equal(1, entity.Touched);
        await db.WfxTouched.UpdateAsync(entity, Ct);
        Assert.Equal(2, entity.Touched);
        await db.WfxTouched.UpdateAsync(entity, e => new { e.Name }, Ct);

        Assert.Equal(3, entity.Touched);
        Assert.Equal(3, await db.WfxTouched.Where(e => e.Id == entity.Id).Select(e => e.Touched).SingleAsync(Ct));
        entity.Touched = 2;
        await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxTouched.UpdateAsync(entity, Ct));
    }

    [Fact]
    public async Task A_range_reads_back_the_values_of_each_row_after_the_triggers()
    {
        await using var db = Db();
        var name = Unique("touch-range");
        var entities = Enumerable.Range(0, 50).Select(i => new WfxTouched { Name = $"{name}-{i}" }).ToList();

        await db.WfxTouched.InsertRangeAsync(entities, Ct);

        var stored = await db.WfxTouched.Where(e => e.Name.StartsWith(name)).ToDictionaryAsync(e => e.Name, Ct);
        Assert.Equal(50, stored.Count);
        Assert.All(entities, e => Assert.Equal((e.Id, e.Touched), (stored[e.Name].Id, stored[e.Name].Touched)));
        Assert.All(entities, e => Assert.Equal(1, e.Touched));
    }

    [Fact]
    public async Task Rows_with_an_assigned_composite_key_are_read_back_too()
    {
        // On SQL Server the text column has another collation than the database.
        await using var db = Db();
        var code = Unique("Code");
        var upper = new WfxTouchedClientKey { Code = code.ToUpperInvariant(), Number = 1, Name = "a" };
        var lower = new WfxTouchedClientKey { Code = code.ToLowerInvariant(), Number = 1, Name = "b" };

        await db.WfxTouchedClientKeys.InsertAsync(upper, Ct);
        await db.WfxTouchedClientKeys.InsertAsync(lower, Ct);
        await db.WfxTouchedClientKeys.UpdateAsync(lower, Ct);
        await db.WfxTouchedClientKeys.InsertRangeAsync([new() { Code = code, Number = 2, Name = "c" }, new() { Code = code, Number = 3, Name = "d" }], Ct);

        Assert.Equal((1, 2), (upper.Touched, lower.Touched));
        Assert.Equal(2, await db.WfxTouchedClientKeys.CountAsync(k => k.Code == code && k.Touched == 1, Ct));
    }

    [Fact]
    public async Task A_row_whose_key_the_database_rounds_is_read_back_too()
    {
        // The column keeps 3 fractional digits.
        await using var db = Db();
        var at = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1_234_560);
        var one = new WfxTouchedTime { Sensor = Random.Shared.Next(), At = at, Name = "a" };
        WfxTouchedTime[] range = [new() { Sensor = one.Sensor, At = at.AddMinutes(1), Name = "b" }, new() { Sensor = one.Sensor, At = at.AddMinutes(2), Name = "c" }];

        await db.WfxTouchedTimes.InsertAsync(one, Ct);
        await db.WfxTouchedTimes.InsertRangeAsync(range, Ct);

        Assert.Equal([1, 1, 1], range.Prepend(one).Select(t => t.Touched));
        Assert.Equal(3, await db.WfxTouchedTimes.CountAsync(t => t.Sensor == one.Sensor && t.Touched == 1, Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_insert_a_trigger_skipped_throws_and_leaves_nothing(bool range)
    {
        await using var db = Db();
        var name = Unique("instead");
        WfxInsteadOf[] entities = range ? [new() { Name = name }, new() { Name = "skip" }] : [new() { Name = "skip" }];
        var error = await Assert.ThrowsAsync<MicroUpdateException>(() => db.WfxInsteadOf.InsertRangeAsync(entities, Ct));

        Assert.Contains("did not return the generated values", error.Message);
        Assert.Equal(0, await db.WfxInsteadOf.CountAsync(e => e.Name == name || e.Name == "skip", Ct));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("transaction")]
    [InlineData("scope")]
    public async Task Writes_whose_row_cannot_be_read_back_throw_and_are_undone(string transaction)
    {
        await using var db = Db();
        var name = Unique("vanish");
        var entity = new WfxTouched { Name = name };
        await db.WfxTouched.InsertAsync(entity, Ct);
        entity.Name = "vanish";

        async Task WriteAsync()
        {
            await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.WfxTouched.UpdateAsync(entity, Ct));
            if (Fixture.IsSqlServer)
            {
                // The trigger stores the row under a key that the INSERT does not return.
                await Assert.ThrowsAsync<MicroUpdateException>(() => db.WfxInsteadOf.InsertAsync(new WfxInsteadOf { Name = name }, Ct));
            }

            await db.WfxTouched.InsertAsync(new WfxTouched { Name = name + "-after" }, Ct);
        }

        switch (transaction)
        {
            case "transaction":
                await using (var tx = await db.BeginTransactionAsync(Ct))
                {
                    await WriteAsync();
                    await tx.CommitAsync(Ct);
                }

                break;
            case "scope":
                using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
                {
                    await WriteAsync();
                    scope.Complete();
                }

                break;
            default:
                await WriteAsync();
                break;
        }

        Assert.Equal(0, await db.WfxInsteadOf.CountAsync(e => e.Name == name, Ct));
        Assert.Equal(1, await db.WfxTouched.CountAsync(e => e.Name == name + "-after", Ct));
        Assert.Equal(name, await db.WfxTouched.Where(e => e.Id == entity.Id).Select(e => e.Name).SingleOrDefaultAsync(Ct));
    }

    [Fact]
    public async Task A_read_back_with_a_second_statement_runs_in_a_transaction()
    {
        // Otherwise another writer could change the row in between, and its row version would be taken for this write's.
        var recorder = new TransactionRecorder();
        await using var db = Db(recorder);
        var entity = new WfxTouched { Name = Unique("touch-tx") };

        await db.WfxTouched.InsertAsync(entity, Ct);
        await db.WfxTouched.UpdateAsync(entity, Ct);
        await db.WfxTouched.DeleteAsync(entity, Ct);

        Assert.Equal([Fixture.IsSqlServer, Fixture.IsSqlServer, false], recorder.InTransaction);
        Assert.Null(db.CurrentTransaction);
    }

    private sealed class TransactionRecorder : IMicroCommandInterceptor
    {
        public List<bool> InTransaction { get; } = [];

        public ValueTask CommandExecutingAsync(DbCommand command, MicroCommandEventData eventData, CancellationToken cancellationToken)
        {
            InTransaction.Add(command.Transaction is not null);
            return default;
        }
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlTriggerReadBackTests(PostgreSqlWritesFixFixture fixture) : TriggerReadBackTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerTriggerReadBackTests(SqlServerWritesFixFixture fixture) : TriggerReadBackTests(fixture);

public class WfxTouched
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    /// <summary>Incremented by a trigger on every insert and update.</summary>
    public int Touched { get; set; }
}

public class WfxTouchedClientKey
{
    public string Code { get; set; } = "";

    public int Number { get; set; }

    public string Name { get; set; } = "";

    public int Touched { get; set; }
}

public class WfxTouchedTime
{
    public int Sensor { get; set; }

    public DateTime At { get; set; }

    public string Name { get; set; } = "";

    public int Touched { get; set; }
}

[Table("WfxInsteadOf")]
public class WfxInsteadOf
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

public sealed class WfxTriggerContext(MicroContextOptions<WfxTriggerContext> options) : MicroContext(options)
{
    public MicroSet<WfxTouched> WfxTouched { get; set; } = null!;

    public MicroSet<WfxTouchedClientKey> WfxTouchedClientKeys { get; set; } = null!;

    public MicroSet<WfxTouchedTime> WfxTouchedTimes { get; set; } = null!;

    public MicroSet<WfxInsteadOf> WfxInsteadOf { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WfxTouched>(e =>
        {
            e.HasTrigger("wfx_touch");
            e.Property(x => x.Touched).ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        });
        modelBuilder.Entity<WfxTouchedClientKey>(e =>
        {
            e.HasKey(x => new { x.Code, x.Number });
            e.HasTrigger("wfx_touch_client");
            e.Property(x => x.Touched).ValueGeneratedOnAddOrUpdate();
        });
        modelBuilder.Entity<WfxTouchedTime>(e =>
        {
            e.HasKey(x => new { x.Sensor, x.At });
            e.HasTrigger("wfx_touch_time");
            e.Property(x => x.Touched).ValueGeneratedOnAddOrUpdate();
        });
        modelBuilder.Entity<WfxInsteadOf>().HasTrigger("wfx_instead_of");
    }
}
