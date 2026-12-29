namespace Rarugitu.EfMicro.IntegrationTests.Fixes.Infra;

/// <summary>
/// Whose values a query reads (FLT-2, FLT-3, FLT-5): an ordinary query reads the context instance its code names, a query
/// filter the executing one; a filter's enum value is stored like the column; a filter that queries its own entity type
/// keeps that type's other filters.
/// </summary>
public abstract class InfraFilterTests(InfraFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_query_written_in_one_context_and_run_by_another_reads_the_first_ones_members()
    {
        await using var mine = new InfraOwnerDb(fixture.Options<InfraOwnerDb>()) { TenantId = 1 };
        await using var other = new InfraOwnerDb(fixture.Options<InfraOwnerDb>()) { TenantId = 2 };
        await using var elsewhere = new InfraVisitorDb(fixture.Options<InfraVisitorDb>()) { TenantId = 1 };
        IQueryable<InfraDoc>[] queries = [mine.MineOf(other), mine.MineAddingZeroOf(other), elsewhere.MineOf(other)];

        foreach (var query in queries)
        {
            for (var run = 0; run < 3; run++)
            {
                Assert.Equal([1, 2, 4, 5], await query.OrderBy(d => d.Id).Select(d => d.Id).ToListAsync(Ct));
            }

            await using var transaction = await other.BeginTransactionAsync(cancellationToken: Ct);
            Assert.Equal(4, await query.ExecuteDeleteAsync(Ct));
            Assert.Equal([3, 6], await other.Docs.OrderBy(d => d.Id).Select(d => d.Id).ToListAsync(Ct));
        }
    }
}

[Collection(PostgreSqlInfraCollection.Name)]
public sealed class PostgreSqlInfraFilterTests(PostgreSqlInfraFixture fixture) : InfraFilterTests(fixture);

[Collection(SqlServerInfraCollection.Name)]
public sealed class SqlServerInfraFilterTests(SqlServerInfraFixture fixture) : InfraFilterTests(fixture);

public abstract class InfraDocDb(MicroContextOptions options) : MicroContext(options)
{
    public int TenantId { get; set; }

    public MicroSet<InfraDoc> Docs { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<InfraDoc>(doc =>
        {
            doc.ToTable("InfraDocs");
            doc.Property(d => d.Status).HasConversion<string>();
            doc.Property(d => d.OptionalStatus).HasConversion<string>();
            doc.HasOne(d => d.Parent).WithMany().HasForeignKey(d => d.ParentId);
        });
}

public sealed class InfraOwnerDb(MicroContextOptions<InfraOwnerDb> options) : InfraDocDb(options)
{
    public IQueryable<InfraDoc> MineOf(InfraDocDb other) => other.Docs.Where(d => d.TenantId == TenantId);

    /// <summary>A computed value, which is evaluated by the interpreter instead of read directly.</summary>
    public IQueryable<InfraDoc> MineAddingZeroOf(InfraDocDb other) => other.Docs.Where(d => d.TenantId == TenantId + 0);
}

/// <summary>Unrelated to the type of the context that runs the query.</summary>
public sealed class InfraVisitorDb(MicroContextOptions<InfraVisitorDb> options) : MicroContext(options)
{
    public int TenantId { get; set; }

    public IQueryable<InfraDoc> MineOf(InfraDocDb other) => other.Docs.Where(d => d.TenantId == TenantId);
}
