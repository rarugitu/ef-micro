using System.Linq.Expressions;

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

    [Theory]
    [InlineData(null)]
    [InlineData(InfraStatus.Secret)]
    public async Task A_filter_on_an_enum_compares_what_the_column_stores(InfraStatus? hidden)
    {
        for (var shape = 0; shape < InfraEnumFilterDb.Shapes; shape++)
        {
            await using var db = new InfraEnumFilterDb(fixture.Options<InfraEnumFilterDb>()) { Shape = shape, Optional = hidden, Plain = hidden ?? InfraStatus.Open };
            var visible = InfraSeed.Docs.Where(db.Filter().Compile()).Select(d => d.Id).ToList();

            Assert.Equal(visible, await db.Docs.OrderBy(d => d.Id).Select(d => d.Id).ToListAsync(Ct));

            await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);
            foreach (var doc in InfraSeed.Docs)
            {
                if (visible.Contains(doc.Id))
                {
                    await db.Docs.UpdateAsync(doc, Ct);
                }
                else
                {
                    await Assert.ThrowsAsync<MicroConcurrencyException>(() => db.Docs.UpdateAsync(doc, Ct));
                }
            }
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

/// <summary>One filter with a comparison per <see cref="Shape"/>, applied to entity writes too.</summary>
public sealed class InfraEnumFilterDb(MicroContextOptions<InfraEnumFilterDb> options) : InfraDocDb(options)
{
    public const int Shapes = 10;

    public int Shape { get; set; }

    public InfraStatus? Optional { get; set; }

    public InfraStatus Plain { get; set; }

    public Expression<Func<InfraDoc, bool>> Filter()
        => d => (Shape != 0 || d.Status != Optional)
                && (Shape != 1 || d.Status == Optional)
                && (Shape != 2 || d.Status != Plain)
                && (Shape != 3 || d.Status == Plain)
                && (Shape != 4 || d.Level != Optional)
                && (Shape != 5 || d.Level == Optional)
                && (Shape != 6 || d.Level != Plain)
                && (Shape != 7 || d.Level == Plain)
                && (Shape != 8 || d.OptionalStatus != Optional)
                && (Shape != 9 || d.OptionalStatus == Optional);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<InfraDoc>().HasQueryFilter("Status", Filter(), applyToWrites: true);
    }
}
