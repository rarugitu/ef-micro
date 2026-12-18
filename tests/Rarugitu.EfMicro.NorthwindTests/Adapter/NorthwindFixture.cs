using Rarugitu.EfMicro.NorthwindTests.Model;

namespace Rarugitu.EfMicro.NorthwindTests;

/// <summary>The part of EF Core's shared-store fixture the ported fixtures override; concrete fixtures create the context.</summary>
public abstract class SharedStoreFixtureBase<TContext>
    where TContext : MicroContext
{
    protected virtual string StoreName => "Northwind";

    protected virtual bool UsePooling => false;

    public ListLoggerFactory ListLoggerFactory { get; } = new();

    public abstract TContext CreateContext();

    protected virtual void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
    }

    protected virtual void OnModelCreating(ModelBuilder modelBuilder, MicroContext context)
    {
    }

    protected virtual Task SeedAsync(TContext context) => Task.CompletedTask;
}

public sealed class PostgreSqlNorthwindFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>
{
    public override NorthwindContext CreateContext()
        => new NorthwindPostgreSqlContext(TestLog.Options(new MicroContextOptionsBuilder<NorthwindPostgreSqlContext>().UseNpgsql(NorthwindDatabase.PostgreSql)));
}

public sealed class SqlServerNorthwindFixture : NorthwindQueryFixtureBase<NoopModelCustomizer>
{
    public override NorthwindContext CreateContext()
        => new NorthwindSqlServerContext(TestLog.Options(new MicroContextOptionsBuilder<NorthwindSqlServerContext>().UseSqlServer(NorthwindDatabase.SqlServer)));
}

public sealed class PostgreSqlFilteredFixture : NorthwindQueryFixtureBase<NorthwindQueryFiltersCustomizer>
{
    public override NorthwindContext CreateContext()
        => new FilteredNorthwindPostgreSqlContext(TestLog.Options(new MicroContextOptionsBuilder<FilteredNorthwindPostgreSqlContext>().UseNpgsql(NorthwindDatabase.PostgreSql)));
}

public sealed class SqlServerFilteredFixture : NorthwindQueryFixtureBase<NorthwindQueryFiltersCustomizer>
{
    public override NorthwindContext CreateContext()
        => new FilteredNorthwindSqlServerContext(TestLog.Options(new MicroContextOptionsBuilder<FilteredNorthwindSqlServerContext>().UseSqlServer(NorthwindDatabase.SqlServer)));
}

public sealed class PostgreSqlBulkUpdatesFixture : NorthwindBulkUpdatesFixture<NoopModelCustomizer>
{
    public override NorthwindContext CreateContext()
        => new NorthwindPostgreSqlContext(TestLog.Options(new MicroContextOptionsBuilder<NorthwindPostgreSqlContext>().UseNpgsql(NorthwindDatabase.PostgreSql)));

    public override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
    {
    }
}

public sealed class SqlServerBulkUpdatesFixture : NorthwindBulkUpdatesFixture<NoopModelCustomizer>
{
    public override NorthwindContext CreateContext()
        => new NorthwindSqlServerContext(TestLog.Options(new MicroContextOptionsBuilder<NorthwindSqlServerContext>().UseSqlServer(NorthwindDatabase.SqlServer)));

    public override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction)
    {
    }
}
