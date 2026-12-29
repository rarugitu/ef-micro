namespace Rarugitu.EfMicro.Tests.Fixes.Infra;

/// <summary>
/// FLT-2: inside a query filter, the entity type's other filters still apply; only a filter that is already being applied is
/// left out, so filters that refer to themselves or to each other end.
/// </summary>
public sealed class InfraRecursiveFilterTests
{
    private static MicroContextOptions Options(bool postgres)
    {
        var builder = new MicroContextOptionsBuilder();
        return postgres ? builder.UseNpgsql("Host=unused").Options : builder.UseSqlServer("Server=unused").Options;
    }

    private static int Count(string sql, string text) => sql.Split(text).Length - 1;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_filters_that_query_their_own_entity_type_each_apply_inside_the_other(bool postgres)
    {
        using var db = new RfSelfDb(Options(postgres));
        var sql = db.Nodes.ToQueryString();

        // Nodes { A { B, tenant }, B { A, tenant }, tenant }: five SELECTs, each with the tenant condition.
        Assert.Equal(5, Count(sql, "FROM "));
        Assert.Equal(5, Count(sql, postgres ? "\"Tenant\" = @" : "[Tenant] = @"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Filters_of_two_entity_types_that_query_each_other_end_and_keep_the_tenant_filters(bool postgres)
    {
        using var db = new RfMutualDb(Options(postgres));
        var tenant = postgres ? "\"Tenant\" = @" : "[Tenant] = @";
        var nodes = db.Nodes.ToQueryString();
        var links = db.Links.ToQueryString();

        // Nodes { Links { Nodes } }, and the other way around.
        Assert.Equal((3, 3), (Count(nodes, "FROM "), Count(nodes, tenant)));
        Assert.Equal((3, 3), (Count(links, "FROM "), Count(links, tenant)));
    }
}

public class RfNode
{
    public int Id { get; set; }

    public int Tenant { get; set; }

    public int ParentId { get; set; }

    public int RootId { get; set; }
}

public class RfLink
{
    public int Id { get; set; }

    public int Tenant { get; set; }

    public int NodeId { get; set; }
}

public sealed class RfSelfDb(MicroContextOptions options) : MicroContext(options)
{
    public int Tenant { get; set; }

    public MicroSet<RfNode> Nodes { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<RfNode>()
            .HasQueryFilter("A", n => Nodes.Any(p => p.Id == n.ParentId))
            .HasQueryFilter("B", n => Nodes.Any(r => r.Id == n.RootId))
            .HasQueryFilter("Tenant", n => n.Tenant == Tenant);
}

public sealed class RfMutualDb(MicroContextOptions options) : MicroContext(options)
{
    public int Tenant { get; set; }

    public MicroSet<RfNode> Nodes { get; set; } = null!;

    public MicroSet<RfLink> Links { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RfNode>()
            .HasQueryFilter("Linked", n => Links.Any(l => l.NodeId == n.Id))
            .HasQueryFilter("Tenant", n => n.Tenant == Tenant);
        modelBuilder.Entity<RfLink>()
            .HasQueryFilter("Known", l => Nodes.Any(n => n.Id == l.NodeId))
            .HasQueryFilter("Tenant", l => l.Tenant == Tenant);
    }
}
