using Rarugitu.EfMicro.NorthwindTests.Model;

namespace Rarugitu.EfMicro.NorthwindTests;

// One context type per provider and per set of filters: EF Micro builds one model per context type.

public class NorthwindPostgreSqlContext(MicroContextOptions options) : NorthwindContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        NorthwindTables.Map(modelBuilder);
        modelBuilder.Entity<Order>().Property(o => o.OrderDate).HasColumnType("timestamp without time zone");
    }
}

public class NorthwindSqlServerContext(MicroContextOptions options) : NorthwindContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        NorthwindTables.Map(modelBuilder);
    }
}

public class FilteredNorthwindPostgreSqlContext(MicroContextOptions options) : NorthwindPostgreSqlContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        ConfigureFilters(modelBuilder);
    }
}

public class FilteredNorthwindSqlServerContext(MicroContextOptions options) : NorthwindSqlServerContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        ConfigureFilters(modelBuilder);
    }
}

internal static class NorthwindTables
{
    public static void Map(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>().ToTable("Customers");
        modelBuilder.Entity<Employee>().ToTable("Employees");
        modelBuilder.Entity<Product>().ToTable("Products");
        modelBuilder.Entity<Order>().ToTable("Orders");
        modelBuilder.Entity<OrderDetail>().ToTable("Order Details");
        modelBuilder.Entity<CustomerQuery>().ToView("CustomerQueries");
        modelBuilder.Entity<OrderQuery>().ToView("OrderQueries");
        modelBuilder.Entity<ProductQuery>().ToView("ProductQueries");
        modelBuilder.Entity<ProductView>().ToView("ProductViews");
        modelBuilder.Entity<CustomerQueryWithQueryFilter>().ToView("CustomerQueriesWithQueryFilter");
    }
}
