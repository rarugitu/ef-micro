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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_filter_that_queries_its_own_entity_type_keeps_the_tenant_filter_inside(bool navigation)
    {
        await using InfraDocDb db = navigation
            ? new InfraParentNavigationDb(fixture.Options<InfraParentNavigationDb>()) { TenantId = 1 }
            : new InfraParentSetDb(fixture.Options<InfraParentSetDb>()) { TenantId = 1 };

        // The public parent of document 2 belongs to tenant 2.
        Assert.Equal([1, 4, 5], await db.Docs.OrderBy(d => d.Id).Select(d => d.Id).ToListAsync(Ct));
        Assert.Equal([1, 2, 4, 5], await db.Docs.IgnoreQueryFilters(["Parent"]).OrderBy(d => d.Id).Select(d => d.Id).ToListAsync(Ct));
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);
        Assert.Equal(3, await db.Docs.ExecuteDeleteAsync(Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_query_reads_a_navigation_of_its_filter_with_all_filters(bool split)
    {
        await using var db = new InfraOneFilterDb(fixture.Options<InfraOneFilterDb>()) { TenantId = 1 };
        var docs = split ? db.Docs.AsSplitQuery() : db.Docs;
        int?[] parents = [null, null, null, 4];

        // The parent of document 2 belongs to tenant 2: the filter may test it, but the query may not return it.
        Assert.Equal(parents, (await docs.Include(d => d.Parent).OrderBy(d => d.Id).ToListAsync(Ct)).Select(d => d.Parent?.Id));
        Assert.Equal(parents, (await docs.OrderBy(d => d.Id).Take(9).Include(d => d.Parent).ToListAsync(Ct)).Select(d => d.Parent?.Id));
        Assert.Equal(parents, await docs.OrderBy(d => d.Id).Select(d => (int?)d.Parent!.Id).ToListAsync(Ct));
        Assert.Equal(parents, (await docs.OrderBy(d => d.Id).Select(d => d.Parent).ToListAsync(Ct)).Select(p => p?.Id));
        Assert.Empty(await docs.Where(d => d.Parent!.TenantId == 2).ToListAsync(Ct));
        await using var transaction = await db.BeginTransactionAsync(cancellationToken: Ct);
        Assert.Equal(0, await db.Docs.Where(d => d.Parent!.TenantId == 2).ExecuteDeleteAsync(Ct));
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

/// <summary>A document is visible with a public parent; the parent is found with a query of the same entity type.</summary>
public sealed class InfraParentSetDb(MicroContextOptions<InfraParentSetDb> options) : InfraDocDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<InfraDoc>()
            .HasQueryFilter("Parent", d => d.ParentId == null || Docs.Any(p => p.Id == d.ParentId && p.Status == InfraStatus.Public))
            .HasQueryFilter("Tenant", d => d.TenantId == TenantId);
    }
}

/// <summary>The same through a navigation.</summary>
public sealed class InfraParentNavigationDb(MicroContextOptions<InfraParentNavigationDb> options) : InfraDocDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<InfraDoc>()
            .HasQueryFilter("Parent", d => d.ParentId == null || d.Parent!.Status == InfraStatus.Public)
            .HasQueryFilter("Tenant", d => d.TenantId == TenantId);
    }
}

/// <summary>The tenant condition and a condition on the parent in one filter.</summary>
public sealed class InfraOneFilterDb(MicroContextOptions<InfraOneFilterDb> options) : InfraDocDb(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<InfraDoc>()
            .HasQueryFilter(d => d.TenantId == TenantId && (d.ParentId == null || d.Parent!.Status == InfraStatus.Public));
    }
}
