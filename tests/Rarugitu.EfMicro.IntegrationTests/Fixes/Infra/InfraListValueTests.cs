using System.Collections;

namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Infra;

/// <summary>
/// QRY-9: the values of a list are read once per execution, for the SQL text and the parameters alike, so a sequence that can
/// be read only once works.
/// </summary>
public abstract class InfraListValueTests(InfraFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A sequence that is empty when it is read again.</summary>
    private sealed class OneShot(params int[] values) : IEnumerable<int>
    {
        public int Reads { get; private set; }

        public IEnumerator<int> GetEnumerator() => (Reads++ == 0 ? values : []).AsEnumerable().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static IQueryable<int> Ids(InfraDb db, IEnumerable<int> ids, bool negated)
        => db.InfraGroups.Where(g => ids.Contains(g.Id) != negated).OrderBy(g => g.Id).Select(g => g.Id);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sequence_is_read_once_per_execution(bool negated)
    {
        int[] expected = negated ? [3] : [1, 2];
        for (var run = 0; run < 3; run++)
        {
            var once = new OneShot(1, 2);
            await using (var db = fixture.Db())
            {
                Assert.Equal(expected, await Ids(db, once, negated).ToListAsync(Ct));
                Assert.Equal(1, once.Reads);
            }

            // The SQL cached for a list of that size fits the next one.
            await using var next = fixture.Db();
            Assert.Equal(expected, await Ids(next, [2, 1], negated).ToListAsync(Ct));
        }

        await using var other = fixture.Db();
        var distinct = new[] { 1, 2, 2 }.Where(new HashSet<int>().Add);
        Assert.Equal(expected, await Ids(other, distinct, negated).ToListAsync(Ct));
        Assert.Equal(expected, await Ids(other, new Queue<int>([1, 2]), negated).ToListAsync(Ct));

        var shown = new OneShot(1, 2);
        Assert.Equal(Ids(other, [1, 2], negated).ToQueryString(), Ids(other, shown, negated).ToQueryString());
    }

    [Fact]
    public async Task A_delete_reads_a_sequence_once()
    {
        await using var db = fixture.Db();
        await using var transaction = await db.BeginTransactionAsync(Ct);
        var keep = new OneShot(1, 2, 3);

        Assert.Equal(27, await db.InfraItems.Where(i => !keep.Contains(i.Id)).ExecuteDeleteAsync(Ct));
        Assert.Equal(1, keep.Reads);
        Assert.Equal([1, 2, 3], await db.InfraItems.Select(i => i.Id).OrderBy(i => i).ToListAsync(Ct));
    }

    [Fact]
    public async Task A_query_filter_reads_a_sequence_once()
    {
        for (var run = 0; run < 2; run++)
        {
            await using var db = new InfraSequenceFilterDb(fixture.Options<InfraSequenceFilterDb>()) { Allowed = new OneShot(1, 3) };
            Assert.Equal([1, 3], await db.InfraGroups.OrderBy(g => g.Id).Select(g => g.Id).ToListAsync(Ct));
        }
    }
}

[Collection(PostgreSqlInfraCollection.Name)]
public sealed class PostgreSqlInfraListValueTests(PostgreSqlInfraFixture fixture) : InfraListValueTests(fixture);

[Collection(SqlServerInfraCollection.Name)]
public sealed class SqlServerInfraListValueTests(SqlServerInfraFixture fixture) : InfraListValueTests(fixture);

/// <summary>A filter on a sequence the context supplies.</summary>
public sealed class InfraSequenceFilterDb(MicroContextOptions<InfraSequenceFilterDb> options) : MicroContext(options)
{
    public IEnumerable<int> Allowed { get; set; } = [];

    public MicroSet<InfraGroup> InfraGroups { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<InfraGroup>().HasQueryFilter(g => Allowed.Contains(g.Id));
}
