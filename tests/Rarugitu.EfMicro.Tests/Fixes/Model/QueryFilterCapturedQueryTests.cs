namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>
/// S-1 (FLT-3): a query captured by a filter is inlined as a subquery bound to the executing context, and a context
/// reached through a getter anywhere in a captured object graph is a model error.
/// </summary>
public class QueryFilterCapturedQueryTests
{
    private static MicroContextOptions Options(bool postgres)
    {
        var builder = new MicroContextOptionsBuilder();
        return postgres ? builder.UseNpgsql("Host=unused").Options : builder.UseSqlServer("Server=unused").Options;
    }

    /// <summary>The values of the filter parameters, read from ToQueryString's parameter declarations.</summary>
    private static string[] FilterValues(string sql)
        => sql.Split('\n')
            .Where(l => l.StartsWith("-- @__ef_filter_", StringComparison.Ordinal) || l.StartsWith("DECLARE @__ef_filter_", StringComparison.Ordinal))
            .Select(l => l[(l.IndexOf('=', StringComparison.Ordinal) + 1)..].Trim().TrimEnd(';').Trim('\''))
            .ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_captured_query_is_a_subquery_with_each_instances_values(bool postgres)
    {
        string firstSql;
        using (var first = new MfCapturedQueryDb(Options(postgres)) { UserId = 7 })
        {
            firstSql = first.Orders.ToQueryString();
        }

        // The first instance is disposed: nothing of it is used any more.
        using var second = new MfCapturedQueryDb(Options(postgres)) { UserId = 8 };
        var secondSql = second.Orders.ToQueryString();

        Assert.Contains("mf_memberships", firstSql, StringComparison.Ordinal);
        Assert.Contains("IN (", firstSql, StringComparison.Ordinal);
        Assert.Equal(["7"], FilterValues(firstSql));
        Assert.Equal(["8"], FilterValues(secondSql));
    }

    [Fact]
    public void A_set_of_the_context_used_in_a_filter_is_a_subquery()
    {
        using var first = new MfSetInFilterDb(Options(postgres: true)) { UserId = 3 };
        using var second = new MfSetInFilterDb(Options(postgres: true)) { UserId = 4 };

        var sql = second.Orders.ToQueryString();

        Assert.Contains("EXISTS", sql, StringComparison.Ordinal);
        Assert.Contains("mf_memberships", sql, StringComparison.Ordinal);
        Assert.Equal(["4"], FilterValues(sql));
        Assert.Equal(["3"], FilterValues(first.Orders.ToQueryString()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Set_called_in_a_filter_is_the_same_subquery_as_the_set_property(bool postgres)
    {
        using var expected = new MfSetInFilterDb(Options(postgres)) { UserId = 3 };
        using var first = new MfSetCallInFilterDb(Options(postgres)) { UserId = 3 };
        using var second = new MfSetCallInFilterDb(Options(postgres)) { UserId = 4 };
        using var configured = new MfSetCallInConfigurationDb(Options(postgres)) { UserId = 3 };

        Assert.Equal(expected.Orders.ToQueryString(), first.Orders.ToQueryString());
        Assert.Equal(["4"], FilterValues(second.Orders.ToQueryString()));
        Assert.Equal(expected.Orders.ToQueryString(), configured.Orders.ToQueryString());
    }

    [Fact]
    public void A_captured_query_used_as_a_sequence_is_a_model_error()
    {
        using var db = new MfQueryAsSequenceDb(Options(postgres: true));

        var message = Assert.Throws<InvalidOperationException>(() => db.Model).Message;

        Assert.Contains("cannot be rebound to the executing context", message, StringComparison.Ordinal);
        Assert.Contains("declare it as IQueryable<T> (not IEnumerable<T>)", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_context_deep_in_a_captured_object_graph_read_through_a_getter_is_a_model_error()
    {
        using var db = new MfDeepHolderDb(Options(postgres: true));

        var message = Assert.Throws<InvalidOperationException>(() => db.Model).Message;

        Assert.Contains("cannot be rebound to the executing context", message, StringComparison.Ordinal);
        Assert.Contains("Tenant", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_context_deep_in_a_captured_object_graph_read_through_fields_is_rebound()
    {
        using var first = new MfDeepFieldsDb(Options(postgres: true)) { TenantId = 1 };
        using var second = new MfDeepFieldsDb(Options(postgres: true)) { TenantId = 2 };

        Assert.Equal(["1"], FilterValues(first.Orders.ToQueryString()));
        Assert.Equal(["2"], FilterValues(second.Orders.ToQueryString()));
    }

    [Fact]
    public void A_cyclic_captured_object_graph_without_the_context_is_valid()
    {
        using var db = new MfCyclicHolderDb(Options(postgres: true));

        Assert.Equal(["5"], FilterValues(db.Orders.ToQueryString()));
    }
}

public class MfMemberOrder
{
    public int Id { get; set; }

    public int TenantId { get; set; }
}

public class MfMembershipRow
{
    public int Id { get; set; }

    public int UserId { get; set; }

    public int TenantId { get; set; }
}

public abstract class MfMembershipDbBase(MicroContextOptions options) : MicroContext(options)
{
    public int UserId { get; set; }

    public int TenantId { get; set; }

    public MicroSet<MfMemberOrder> Orders { get; set; } = null!;

    public MicroSet<MfMembershipRow> Memberships { get; set; } = null!;

    protected static void MapMemberships(ModelBuilder modelBuilder) => modelBuilder.Entity<MfMembershipRow>().ToTable("mf_memberships");
}

public sealed class MfCapturedQueryDb(MicroContextOptions options) : MfMembershipDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        MapMemberships(modelBuilder);
        var allowed = Memberships.Where(m => m.UserId == UserId).Select(m => m.TenantId);
        modelBuilder.Entity<MfMemberOrder>().HasQueryFilter(o => allowed.Contains(o.TenantId));
    }
}

public sealed class MfSetInFilterDb(MicroContextOptions options) : MfMembershipDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        MapMemberships(modelBuilder);
        modelBuilder.Entity<MfMemberOrder>().HasQueryFilter(o => Memberships.Any(m => m.UserId == UserId && m.TenantId == o.TenantId));
    }
}

public sealed class MfSetCallInFilterDb(MicroContextOptions options) : MfMembershipDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        MapMemberships(modelBuilder);
        modelBuilder.Entity<MfMemberOrder>().HasQueryFilter(o => Set<MfMembershipRow>().Any(m => m.UserId == UserId && m.TenantId == o.TenantId));
    }
}

public sealed class MfSetCallInConfigurationDb(MicroContextOptions options) : MfMembershipDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        MapMemberships(modelBuilder);
        modelBuilder.ApplyConfiguration(new MfSetCallConfiguration(this));
    }
}

internal sealed class MfSetCallConfiguration(MfMembershipDbBase db) : IEntityTypeConfiguration<MfMemberOrder>
{
    public void Configure(EntityTypeBuilder<MfMemberOrder> builder)
        => builder.HasQueryFilter(o => db.Set<MfMembershipRow>().Any(m => m.UserId == db.UserId && m.TenantId == o.TenantId));
}

public sealed class MfQueryAsSequenceDb(MicroContextOptions options) : MfMembershipDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        MapMemberships(modelBuilder);
        IEnumerable<int> allowed = Memberships.Where(m => m.UserId == UserId).Select(m => m.TenantId);
        modelBuilder.Entity<MfMemberOrder>().HasQueryFilter(o => allowed.Contains(o.TenantId));
    }
}

public sealed class MfLevel3(MfMembershipDbBase db)
{
    public MfMembershipDbBase Db = db;
}

public sealed class MfLevel2(MfLevel3 next)
{
    public MfLevel3 Next = next;
}

public sealed class MfLevel1(MfLevel2 next)
{
    public MfLevel2 Next = next;
}

/// <summary>Holds the context three objects down and reads it through a getter.</summary>
public sealed class MfDeepHolder(MfLevel1 next)
{
    public MfLevel1 Next = next;

    public int Tenant => Next.Next.Next.Db.TenantId;
}

public sealed class MfDeepHolderDb(MicroContextOptions options) : MfMembershipDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var h = new MfDeepHolder(new MfLevel1(new MfLevel2(new MfLevel3(this))));
        modelBuilder.Entity<MfMemberOrder>().HasQueryFilter(o => o.TenantId == h.Tenant);
    }
}

public sealed class MfDeepFieldsDb(MicroContextOptions options) : MfMembershipDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var h = new MfDeepHolder(new MfLevel1(new MfLevel2(new MfLevel3(this))));
        modelBuilder.Entity<MfMemberOrder>().HasQueryFilter(o => o.TenantId == h.Next.Next.Next.Db.TenantId);
    }
}

public sealed class MfCyclicNode
{
    public MfCyclicNode? Next;

    public int Value { get; init; }
}

public sealed class MfCyclicHolderDb(MicroContextOptions options) : MfMembershipDbBase(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var node = new MfCyclicNode { Value = 5 };
        node.Next = new MfCyclicNode { Next = node, Value = 6 };
        modelBuilder.Entity<MfMemberOrder>().HasQueryFilter(o => o.TenantId == MicroFilter.Shared(node.Value));
    }
}
