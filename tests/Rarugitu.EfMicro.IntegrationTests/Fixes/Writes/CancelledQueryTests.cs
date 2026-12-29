namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Writes;

/// <summary>
/// QRY-5: a query that ends early because its token was cancelled throws <see cref="OperationCanceledException"/>. What
/// the driver throws depends on the moment, so the delays differ.
/// </summary>
public abstract class CancelledQueryTests(WritesFixFixture fixture) : WritesFixTestBase(fixture)
{
    [Theory]
    [InlineData("list")]
    [InlineData("first")]
    [InlineData("split")]
    public async Task A_cancelled_query_throws_OperationCanceledException(string operation)
    {
        await using var db = new WfxSeedContext(Fixture.UseProvider(new MicroContextOptionsBuilder<WfxSeedContext>()).Options);

        // 32,768 rows: every query, also each statement of the split one, takes some milliseconds, so that a cancellation
        // can arrive while it runs.
        var rows = from a in db.Seeds
                   from b in db.Seeds
                   from c in db.Seeds
                   from d in db.Seeds
                   from e in db.Seeds
                   select new { Sum = a.Id + b.Id + c.Id + d.Id, e.Text };
        Task RunAsync(CancellationToken token)
            => operation switch
            {
                "list" => rows.ToListAsync(token),
                "first" => rows.OrderBy(r => r.Sum).ThenBy(r => r.Text).FirstAsync(token),
                _ => db.Seeds.Where(s => rows.Sum(r => r.Sum) > s.Id).Include(s => s.Children).AsSplitQuery().ToListAsync(token),
            };

        await RunAsync(Ct);
        var canceled = 0;
        for (var run = 0; run < 40; run++)
        {
            using var cancellation = new CancellationTokenSource();
            var query = RunAsync(cancellation.Token);
            var delay = System.Diagnostics.Stopwatch.StartNew();
            while (delay.Elapsed < TimeSpan.FromMicroseconds(100 * run))
            {
                await Task.Yield();
            }

            await cancellation.CancelAsync();
            try
            {
                await query;
            }
            catch (OperationCanceledException)
            {
                canceled++;
            }
        }

        Assert.NotEqual(0, canceled);
    }
}

[Collection(PostgreSqlWritesFixCollection.Name)]
public sealed class PostgreSqlCancelledQueryTests(PostgreSqlWritesFixFixture fixture) : CancelledQueryTests(fixture);

[Collection(SqlServerWritesFixCollection.Name)]
public sealed class SqlServerCancelledQueryTests(SqlServerWritesFixFixture fixture) : CancelledQueryTests(fixture);

public class WfxSeed
{
    public int Id { get; set; }

    public string Text { get; set; } = "";

    public int? ParentId { get; set; }

    public List<WfxSeed> Children { get; set; } = [];
}

public sealed class WfxSeedContext(MicroContextOptions<WfxSeedContext> options) : MicroContext(options)
{
    public MicroSet<WfxSeed> Seeds { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<WfxSeed>().ToTable("WfxSeeds").HasMany(s => s.Children).WithOne().HasForeignKey(s => s.ParentId);
}
